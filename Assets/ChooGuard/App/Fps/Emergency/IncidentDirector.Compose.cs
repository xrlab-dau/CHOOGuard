using System.Collections;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.Linq;
using Newtonsoft.Json;
using UnityEngine;

namespace ChooGuard.App.Fps.Emergency
{
    /// <summary>
    /// The real-time composition loop. The candidates (every cause or development the live world makes possible now, see
    /// Origins/Developments) are listed on a heartbeat and again the moment the situation changes; JEV rates how imminent
    /// each one is (a Score per candidate, all in one request over a focused state); the game turns the levels into hazard
    /// rates and draws with competing risks over the game time that has passed. A rating is reused until the candidate
    /// changes, the situation the state describes changes, or it grows old, so JEV is asked when there is something new to
    /// judge rather than on a timer. Nothing here uses <c>world.Random</c>, and nothing runs without JEV.
    /// </summary>
    public sealed partial class IncidentDirector
    {
        /// <summary>
        /// Environment variable a calibration run sets to scale every hazard rate (see plan.md, 실시간 판단 디렉터): it records
        /// hazard trajectories with almost no events. Read only in the editor and in development builds; a shipped player
        /// always runs at 1.
        /// </summary>
        public const string RateScaleVariable = "CHOOGUARD_RATE_SCALE";

        private float rateScale = 1f;

        private const float HeartbeatSeconds = 1f;
        /// <summary>How often the cheap situation signature (hazards, train stage, escalators, staff response) is compared.</summary>
        private const float WatchSeconds = .25f;
        /// <summary>
        /// A rating is renewed after this long even when its cause is unchanged. With a large world the queue rotates through
        /// all current causes, while developments receive priority. Ratings expire separately at MaxJudgmentAge.
        /// </summary>
        private const float JudgmentLife = 12f;
        /// <summary>A rating whose description drifted (a walking person's place changed) is renewed at most this often.</summary>
        private const float RejudgeSeconds = 4f;
        /// <summary>A rating older than this (JEV silent or over budget) stops counting toward the hazard.</summary>
        private const float MaxJudgmentAge = 30f;
        /// <summary>The longest game time one draw covers: time nobody judged is not made up later.</summary>
        private const float MaxStep = 5f;
        private const int MaxQuestions = 100;

        private sealed class Candidate
        {
            public string Key, Description;
            public Transition Transition;
            public ImminenceScale Scale;
            /// <summary>JEV's probability per imminence level for <see cref="Description"/>; null until rated.</summary>
            public float[] Levels;
            /// <summary>Events per second, from <see cref="Levels"/> and the scale's table.</summary>
            public float Rate;
            public float JudgedAt = -1;
            /// <summary>When the candidate was last put to JEV (it may not have been answered): a candidate that was asked and not answered waits behind ones never asked.</summary>
            public float AskedAt = float.NegativeInfinity;
            public int JudgedState, FairOrder;
            /// <summary>The description changed since the rating (a walking person's place): the rating still counts until the new one arrives.</summary>
            public bool Stale;
            public bool Seen;

            public bool Rated => JudgedAt >= 0;

            /// <summary>The candidate became a different kind of thing (its scale changed): the old rating means nothing.</summary>
            public void Forget()
            {
                Levels = null;
                Rate = 0;
                JudgedAt = -1;
                Stale = false;
                AskedAt = float.NegativeInfinity;
            }
        }

        private readonly Dictionary<string, Candidate> candidates = new Dictionary<string, Candidate>();
        private readonly List<Candidate> gone = new List<Candidate>();
        private readonly List<float> rates = new List<float>();
        private readonly List<Candidate> drawn = new List<Candidate>();
        private System.Random drawRandom;
        private float nextBeat, nextWatch, integratedAt, lastEmergencyAt = -1;
        private int watchHash, stateHash;
        private bool judging, applying, beatWanted;
        private Dictionary<string, object> lastFocus;
        // 박동 하나는 여러 프레임에 나누어 한다: 한 프레임의 몫을 다 쓰면 다음 프레임으로 넘긴다(목록 전체를 한 프레임에 만들면 수 ms 가 든다).
        private IEnumerator<bool> beat;
        private List<Transition> listed;
        private Cost beatCost, beatRequest;
        private bool beatRequested;
        private float beatKilobytes;
        private long sliceEnds;
        /// <summary>The director's share of one frame (wall clock): when it is spent the heartbeat goes on in the next frame.</summary>
        private const float SliceMilliseconds = .35f;
        private static readonly long SliceTicks = (long)(SliceMilliseconds * Stopwatch.Frequency / 1000.0);

        /// <summary>True once this frame's share is spent; listing code ends its step there.</summary>
        private bool SliceSpent => Stopwatch.GetTimestamp() >= sliceEnds;

        private void BeginCompose()
        {
            // 사건 추첨은 세계의 난수와 따로 굴린다: 판단이 몇 번 오갔는지가 승객·열차의 난수 흐름을 바꾸지 않는다.
            drawRandom = new System.Random(world.Seed ^ 0x0d1ce5);
#if UNITY_EDITOR || DEVELOPMENT_BUILD
            if (float.TryParse(System.Environment.GetEnvironmentVariable(RateScaleVariable), NumberStyles.Float, CultureInfo.InvariantCulture, out float scale) && scale >= 0) rateScale = scale;
#endif
            log.Director.RateScale = rateScale;
        }

        private void Compose()
        {
            // 비상상황은 JEV 만 만든다. JEV 가 없으면 후보를 만들지도 않는다. 연습 근무는 그 한 건 말고 아무것도 짓지 않는다.
            if (Practicing || NaturalGenerationPaused || jev == null || !jev.Available || session.Player.IsPaused) return;
            float now = session.ShiftSeconds;
            if (now >= nextBeat) beatWanted = true;
            if (now >= nextWatch)
            {
                nextWatch = now + WatchSeconds;
                int hash = SituationHash();
                if (hash != watchHash) { watchHash = hash; beatWanted = true; }
            }
            // 박동은 겹치지 않는다: 박동이 진행 중이면 다음 박동은 끝난 뒤에 이어 한다.
            if (beat == null && beatWanted)
            {
                beatWanted = false;
                nextBeat = now + HeartbeatSeconds;
                listed = listed ?? new List<Transition>();
                listed.Clear();
                listingRoster = listingRoster ?? new Roster(this);
                beat = HeartbeatSteps().GetEnumerator();
                beatCost = default;
                beatRequested = false;
                beatKilobytes = 0;
            }
            if (beat != null) StepBeat();
        }

        /// <summary>
        /// Something that changes what could happen or how likely it is: a hazard's state, the train stage, a late boarder at
        /// a closing door, escalators stopping or starting, what the staff member or an agency has done. Compared on a few
        /// hundred microseconds' worth of hashing, so a change is answered within a quarter of a second.
        /// </summary>
        private int SituationHash()
        {
            unchecked
            {
                int h = 17;
                foreach (var hazard in HazardRegistry.Active) h = ((h * 31 + hazard.Id.GetHashCode()) * 31 + hazard.State.GetHashCode()) * 31 + hazard.Visible.GetHashCode();
                if (Train != null)
                {
                    h = (h * 31 + (int)Train.Stage) * 31 + Train.Holds.Count;
                    if (Train.Stage == TrainService.Phase.Closing) h = h * 31 + (AnyLateBoarder() ? 1 : 0);
                }
                int running = 0;
                foreach (var escalator in world.InstalledEscalators) if (escalator.Running) running++;
                h = h * 31 + running;
                return h * 31 + reported.Count + 7 * calledBy.Count + 13 * arrived.Count + 3 * known.Count + (announced ? 1 : 0) + (alarm ? 2 : 0) + (handedOver ? 4 : 0);
            }
        }

        private bool AnyLateBoarder()
        {
            foreach (var car in Train.Cars) if (LateBoarder(car) != null) return true;
            return false;
        }

        // ── 후보 ────────────────────────────────────────────────────────────

        /// <summary>
        /// What could happen next, one source per step: a new emergency while none is going on; otherwise developments of
        /// the current incident. Independent origins are ineligible until the shift has ended.
        /// </summary>
        private IEnumerable<bool> ListingSteps(List<Transition> into, Roster roster)
        {
            if (Stage == Phase.Calm)
            {
                foreach (var step in OriginSteps(into, roster)) yield return step;
                yield break;
            }
            foreach (var step in DevelopmentSteps(into)) yield return step;
        }

        /// <summary>Brings the candidate set in line with the fresh list: new ones appear, ones whose text changed are marked for a new rating, ones no longer possible go.</summary>
        private void Reconcile(List<Transition> list)
        {
            foreach (var candidate in candidates.Values) candidate.Seen = false;
            foreach (var transition in list)
            {
                var scale = !transition.Origin ? ImminenceScale.Development : Stage == Phase.Calm ? ImminenceScale.CalmOrigin : ImminenceScale.IncidentOrigin;
                if (!candidates.TryGetValue(transition.Key, out var candidate)) candidates[transition.Key] = candidate = new Candidate { Key = transition.Key, FairOrder = Stable(transition.Key, 911) };
                else if (candidate.Scale != scale) candidate.Forget();
                else if (candidate.Description != transition.Description) candidate.Stale = true;
                candidate.Transition = transition;
                candidate.Description = transition.Description;
                candidate.Scale = scale;
                candidate.Seen = true;
            }
            gone.Clear();
            foreach (var candidate in candidates.Values) if (!candidate.Seen) gone.Add(candidate);
            foreach (var candidate in gone) candidates.Remove(candidate.Key);
        }

        // ── 판단 ────────────────────────────────────────────────────────────

        /// <summary>
        /// One frame's share of the heartbeat. The heartbeat is a sequence of steps that each end when <see cref="SliceSpent"/>,
        /// so it takes as many frames as its work needs and no frame carries much of it.
        /// </summary>
        private void StepBeat()
        {
            var span = DirectorSpan.Begin();
            long heap = System.GC.GetTotalMemory(false);
            sliceEnds = Stopwatch.GetTimestamp() + SliceTicks;
            bool more = beat.MoveNext();
            var cost = span.Stop();
            beatCost += cost;
            beatKilobytes += Allocated(heap);
            if (more)
            {
                log.Director.Slice(DirectorRecord.SliceKind.Step, cost);
                return;
            }
            beat = null;
            log.Director.Beat(beatRequested ? beatCost - beatRequest : beatCost, beatRequested ? beatRequest : (Cost?)null, beatKilobytes);
            log.Director.Slice(DirectorRecord.SliceKind.Close, cost);
        }

        /// <summary>
        /// One heartbeat: lists the candidates, reconciles them with the ones already rated, builds the state, asks JEV for
        /// the ratings that are due and draws.
        /// </summary>
        private IEnumerable<bool> HeartbeatSteps()
        {
            foreach (var step in ListingSteps(listed, listingRoster)) yield return step;
            Distinct(listed);
            Reconcile(listed);
            if (SliceSpent) yield return true;
            lastFocus = Focus(session.ShiftSeconds, out stateHash);
            if (SliceSpent) yield return true;
            float now = session.ShiftSeconds;
            // A chosen transition needs the same Director slot as routine ratings.
            // Draw first so a free slot goes to its magnitude before the next batch.
            Integrate(now);
            if (!judging && !applying)
            {
                var asking = DirectorSpan.Begin();
                if (SendDue(now, lastFocus))
                {
                    beatRequest = asking.Stop();
                    beatRequested = true;
                }
            }
        }

        /// <summary>
        /// Kilobytes allocated since <paramref name="heapBefore"/> (managed heap in use; a collection in between makes it
        /// read low, never high — 0 at worst).
        /// </summary>
        private static float Allocated(long heapBefore) => Mathf.Max(0, System.GC.GetTotalMemory(false) - heapBefore) / 1024f;

        private bool AnyUnrated()
        {
            foreach (var candidate in candidates.Values) if (SubjectAlive(candidate) && !candidate.Rated) return true;
            return false;
        }

        /// <summary>
        /// The rating needs asking for: none yet (and not asked a moment ago), made under another situation, the description drifted
        /// (not too often) or it is older than <paramref name="life"/>.
        /// </summary>
        private bool Due(Candidate candidate, float now, float life) =>
            SubjectAlive(candidate) && (candidate.Rated
                ? candidate.JudgedState != stateHash || now - candidate.JudgedAt >= life || candidate.Stale && now - candidate.JudgedAt >= RejudgeSeconds
                : now - candidate.AskedAt >= RejudgeSeconds);

        /// <summary>When a candidate was last put to JEV or rated, whichever is later (never asked: before everything).</summary>
        private static float LastAttempt(Candidate candidate) => Mathf.Max(candidate.JudgedAt, candidate.AskedAt);

        private static int LongestWaitingFirst(Candidate a, Candidate b)
        {
            bool firstDevelopment = a.Scale == ImminenceScale.Development, secondDevelopment = b.Scale == ImminenceScale.Development;
            if (firstDevelopment != secondDevelopment) return firstDevelopment ? -1 : 1;
            int waiting = LastAttempt(a).CompareTo(LastAttempt(b));
            if (waiting != 0) return waiting;
            int fair = a.FairOrder.CompareTo(b.FairOrder);
            return fair != 0 ? fair : string.CompareOrdinal(a.Key, b.Key);
        }

        /// <summary>
        /// Asks JEV about every candidate that is new, changed, judged under another situation or old, at most <see cref="MaxQuestions"/>
        /// in one request: developments first, then longest-waiting. Equal waits use a cached shift-seeded key order, not
        /// source-list or dictionary order, so every cause comes round regardless of family, floor, distance or visibility.
        /// False when nothing needed asking or JEV cannot be asked now.
        /// </summary>
        private bool SendDue(float now, Dictionary<string, object> focus)
        {
            if (applying || NaturalGenerationPaused || session.Player.IsPaused || Stage == Phase.Ended) return false;
            bool needed = false;
            foreach (var candidate in candidates.Values)
                if (Due(candidate, now, JudgmentLife)) { needed = true; break; }
            if (!needed || !jev.CanSend(JevLane.Director)) return false;
            // 하나라도 물어야 하면 곧 낡을 것도 함께 묻는다(요청 수를 줄인다). 오래 기다린 것부터.
            var batch = new List<Candidate>();
            foreach (var candidate in candidates.Values)
                if (Due(candidate, now, JudgmentLife * .5f)) batch.Add(candidate);
            batch.Sort(LongestWaitingFirst);
            if (batch.Count > MaxQuestions) batch.RemoveRange(MaxQuestions, batch.Count - MaxQuestions);
            var questions = new List<JevChoice>(batch.Count);
            var descriptions = new List<string>(batch.Count);
            foreach (var candidate in batch)
            {
                candidate.AskedAt = now;
                questions.Add(new JevChoice
                {
                    Id = candidate.Key, Instructions = Imminence.Instructions(candidate.Description), Levels = Imminence.Levels(candidate.Scale),
                    Kind = candidate.Transition.Kind,
                    Scale = candidate.Scale == ImminenceScale.CalmOrigin ? nameof(ImminenceScale.CalmOrigin) :
                        candidate.Scale == ImminenceScale.IncidentOrigin ? nameof(ImminenceScale.IncidentOrigin) : nameof(ImminenceScale.Development),
                });
                descriptions.Add(candidate.Description);
            }
            int askedState = stateHash;
            int epoch = compositionEpoch;
            judging = true;
            StartCoroutine(jev.Ask("judge", focus, questions, answers =>
            {
                if (epoch == compositionEpoch && !NaturalGenerationPaused && this != null)
                    Judged(answers, batch, descriptions, askedState, now);
            }, JevLane.Director));
            return true;
        }

        private void Judged(Dictionary<string, JevAnswer> answers, List<Candidate> batch, List<string> descriptions, int askedState, float askedAt)
        {
            var span = DirectorSpan.Begin();
            judging = false;
            if (Stage == Phase.Ended || NaturalGenerationPaused) return;
            if (answers == null) { log.Director.Round(false); NoticeSilence(); return; }
            log.Director.Round(true);
            for (int i = 0; i < batch.Count; i++)
            {
                var candidate = batch[i];
                if (!answers.TryGetValue(candidate.Key, out var answer)) continue;
                // 답이 오는 사이 그 후보가 사라졌으면 그 답은 버린다. 이야기가 조금 달라졌으면(사람이 걸어 자리가 바뀜) 답은 받고 다시 묻는다.
                if (!candidates.TryGetValue(candidate.Key, out var live) || live != candidate) continue;
                candidate.Levels = answer.LevelProbabilities(Imminence.LevelCount);
                candidate.Rate = Imminence.Rate(candidate.Scale, candidate.Levels);
                candidate.JudgedAt = askedAt;
                candidate.JudgedState = askedState;
                candidate.Stale = candidate.Description != descriptions[i];
                log.Director.Rated(candidate.Scale, candidate.Levels);
            }
            // 판단하는 사이 상황이 또 바뀌었으면 바로 다시 판단하고, 새로 생긴 후보가 있으면 다음 박동을 기다리지 않고 바로 묻는다.
            if (askedState != stateHash) nextBeat = 0;
            Integrate(session.ShiftSeconds);
            if (!applying && lastFocus != null && AnyUnrated()) SendDue(session.ShiftSeconds, lastFocus);
            log.Director.Slice(DirectorRecord.SliceKind.Answer, span.Stop());
        }

        private void NoticeSilence()
        {
            if ((!jev.Rejected && jev.FailuresInARowOf(JevLane.Director) < 3) || session.ShiftSeconds < jevNoticeAt) return;
            jevNoticeAt = session.ShiftSeconds + 90;
            session.Hud.Toast(jev.Rejected ? "JEV 가 키를 거부했습니다 · 타이틀에서 다시 입력하세요" :
                "사건 판단 대기 · " + jev.StatusOf(JevLane.Director) + " · Tab에서 연결 상태 확인", 5f);
        }

        // ── 추첨 ────────────────────────────────────────────────────────────

        /// <summary>
        /// Draws against the hazard over the game time since the last step: every candidate with a rating of its own has its
        /// rate for that stretch (a rating is kept while the new one is on its way, and stops counting after
        /// <see cref="MaxJudgmentAge"/>; a candidate JEV has not rated yet contributes nothing), something happens with
        /// probability 1 − exp(−Σrate · time) and which one follows the rates. The shift's <b>first</b> new emergency does not
        /// wait on that clock: as soon as JEV has rated one origin it is drawn straight away (<see cref="FirstOrigin"/>), so a
        /// shift begins with an emergency instead of a quiet stretch. Everything after it — separate new emergencies and every
        /// development — runs on the hazard rates as before. New emergencies share one station-level budget
        /// (<see cref="Imminence.OriginShare"/>) among the origins that carry a rating now, so a longer list adds variety, never
        /// frequency, and how much of a long list JEV has got round to does not change how often the station has an emergency.
        /// </summary>
        private void Integrate(float now)
        {
            if (session.Player.IsPaused || NaturalGenerationPaused || Stage == Phase.Ended) { integratedAt = now; return; }
            float dt = Mathf.Clamp(now - integratedAt, 0, MaxStep);
            integratedAt = now;
            rates.Clear();
            drawn.Clear();
            float origin = 0, development = 0, share = Imminence.OriginShare(JudgedOrigins(now));
            int first = -1, second = -1, third = -1, valid = 0;
            foreach (var candidate in candidates.Values)
            {
                if (!Counts(candidate, now)) continue;
                valid++;
                bool isOrigin = candidate.Scale != ImminenceScale.Development;
                float rate = candidate.Rate * rateScale * (isOrigin ? share : 1f);
                if (rate <= 0) continue;
                rates.Add(rate);
                drawn.Add(candidate);
                if (isOrigin) origin += rate; else development += rate;
                int index = rates.Count - 1;
                if (first < 0 || rate > rates[first]) { third = second; second = first; first = index; }
                else if (second < 0 || rate > rates[second]) { third = second; second = index; }
                else if (third < 0 || rate > rates[third]) third = index;
            }
            if (dt > 0) log.Director.Trace(dt, origin, development, candidates.Count, valid, Terms(first, second, third));
            if (applying || dt <= 0) return;
            // 첫 사건은 위험률 시계를 기다리지 않는다. 그 뒤로는 평소대로 경쟁 위험으로 추첨한다.
            int pick = lastEmergencyAt < 0 ? FirstOrigin() : CompetingRisks.Draw(rates, dt, drawRandom);
            if (pick >= 0) Happen(drawn[pick], rates[pick]);
        }

        /// <summary>
        /// The origin that opens the shift, by its share of the rated origins' hazard, or −1 while JEV has rated none.
        /// </summary>
        /// <remarks>
        /// 무엇이 일어날지는 여전히 세계와 JEV 가 정한다 — 바뀐 것은 <b>시각</b>뿐이다. 후보는 지금 역에 있는 사람·물건에서
        /// 나온 것 그대로이고, 그중 하나를 고르는 저울도 JEV 가 매긴 임박도에서 나온 위험률 그대로다. 종류·장소·크기를 미리
        /// 정하지 않으므로 하드룰(<c>.agents/rules/jev-emergency-composition.md</c>)의 금지에 걸리지 않는다.
        ///
        /// 전개(development)는 고르지 않는다. 첫 사건이 없으면 전개할 것도 없으므로 원인만 본다.
        ///
        /// JEV 가 아직 아무 원인도 판단하지 않았으면 −1 — 그 판이 비는 것이지 대신 지어내지 않는다. 뽑은 뒤 그 사람·물건이
        /// 사라졌으면(<see cref="Fresh"/> 가 null) 그 판은 그냥 지나가고 <see cref="lastEmergencyAt"/> 가 아직 비어 있으므로
        /// 다음 판에서 다시 고른다.
        /// </remarks>
        private int FirstOrigin()
        {
            float total = 0;
            for (int i = 0; i < drawn.Count; i++) if (drawn[i].Scale != ImminenceScale.Development) total += rates[i];
            if (total <= 0) return -1;
            double roll = drawRandom.NextDouble() * total;
            int last = -1;
            for (int i = 0; i < drawn.Count; i++)
            {
                if (drawn[i].Scale == ImminenceScale.Development) continue;
                last = i;
                roll -= rates[i];
                if (roll <= 0) return i;
            }
            return last;
        }

        /// <summary>The candidate has a rating of its own that still counts toward the hazard.</summary>
        private static bool Counts(Candidate candidate, float now) => SubjectAlive(candidate) && candidate.Rated && now - candidate.JudgedAt <= MaxJudgmentAge;

        /// <summary>A sliced snapshot may outlive a departing person; a destroyed Unity subject cannot be judged or drawn.</summary>
        private static bool SubjectAlive(Candidate candidate) => !(candidate.Transition.Subject is UnityEngine.Object subject) || subject != null;

        /// <summary>How many origins carry a rating that counts: the number the station's hazard budget for new emergencies is shared among.</summary>
        private int JudgedOrigins(float now)
        {
            int count = 0;
            foreach (var candidate in candidates.Values) if (candidate.Scale != ImminenceScale.Development && Counts(candidate, now)) count++;
            return count;
        }

        /// <summary>The highest rates right now as key:events per second, for the record.</summary>
        private string Terms(params int[] indices)
        {
            var text = new System.Text.StringBuilder();
            foreach (int index in indices)
                if (index >= 0) text.Append(text.Length > 0 ? " " : "").Append(drawn[index].Key).Append(':').Append(rates[index].ToString("0.#####"));
            return text.ToString();
        }

        /// <summary>The draw picked <paramref name="chosen"/>: check it is still possible, ask how strongly it plays out, and make it happen.</summary>
        private void Happen(Candidate chosen, float rate)
        {
            string detail = "JEV 수준 확률 " + string.Join("/", System.Array.ConvertAll(chosen.Levels, p => p.ToString("0.00"))) + " · 초당 " + rate.ToString("0.#####") + " / 후보 " + candidates.Count + "개";
            var fresh = Fresh(chosen);
            if (fresh == null) { log.Director.Vanish(chosen.Key, chosen.Scale != ImminenceScale.Development, false); return; }
            if (fresh.Levels == null) { Execute(fresh, .5f, candidates.Count, detail); return; }
            applying = true;
            StartCoroutine(CompleteChosen(chosen, detail, RequestMagnitude));
        }

        private IEnumerator RequestMagnitude(Dictionary<string, object> focus, JevChoice question,
            System.Action<Dictionary<string, JevAnswer>> done) =>
            jev.Ask("magnitude", focus, new[] { question }, done, JevLane.Director);

        /// <summary>
        /// Keeps one already-drawn transition while its slot, budget or connection recovers.
        /// Ratings cannot take its slot. Every attempt and the final answer recheck the live
        /// subject; no event is made without JEV's magnitude. The request delegate allows
        /// offline tests of this scheduling path without changing the production endpoint.
        /// </summary>
        private IEnumerator CompleteChosen(Candidate chosen, string detail,
            System.Func<Dictionary<string, object>, JevChoice, System.Action<Dictionary<string, JevAnswer>>, IEnumerator> ask)
        {
            int epoch = compositionEpoch;
            applying = true;
            try
            {
                while (Stage != Phase.Ended && jev.Available && epoch == compositionEpoch && !NaturalGenerationPaused)
                {
                    var fresh = Fresh(chosen);
                    if (fresh == null)
                    {
                        log.Director.Vanish(chosen.Key, chosen.Scale != ImminenceScale.Development, false);
                        yield break;
                    }
                    if (fresh.Levels == null) { Execute(fresh, .5f, candidates.Count, detail); yield break; }
                    if (session.Player.IsPaused || !jev.CanSend(JevLane.Director))
                    {
                        yield return new WaitForSecondsRealtime(.25f);
                        continue;
                    }
                    var question = new JevChoice
                    {
                        Id = "magnitude",
                        Instructions = "This is now happening at Busan Station: " + fresh.Description + " How does it play out? Give each level the probability that it plays out that way for this person and place; the game draws one from your probabilities.",
                        Levels = fresh.Levels,
                    };
                    var focus = Focus(session.ShiftSeconds, out _);
                    Dictionary<string, JevAnswer> answers = null;
                    yield return ask(focus, question, reply => answers = reply);
                    if (Stage == Phase.Ended || !jev.Available || epoch != compositionEpoch || NaturalGenerationPaused) yield break;
                    if (answers == null || !answers.TryGetValue("magnitude", out var answer))
                    {
                        log.Director.Round(false);
                        NoticeSilence();
                        yield return new WaitForSecondsRealtime(.25f);
                        continue;
                    }
                    // A removed or changed scale cannot consume an answer for the old subject.
                    var again = Fresh(chosen);
                    if (again == null || again.Levels == null || !again.Levels.SequenceEqual(question.Levels))
                    {
                        log.Director.Vanish(chosen.Key, chosen.Scale != ImminenceScale.Development, true);
                        yield break;
                    }
                    // A manual pause must not apply a world transition behind the pause menu.
                    while (session.Player.IsPaused && Stage != Phase.Ended && jev.Available && epoch == compositionEpoch && !NaturalGenerationPaused) yield return null;
                    if (Stage == Phase.Ended || !jev.Available || epoch != compositionEpoch || NaturalGenerationPaused) yield break;
                    again = Fresh(chosen);
                    if (again == null || again.Levels == null || !again.Levels.SequenceEqual(question.Levels))
                    {
                        log.Director.Vanish(chosen.Key, chosen.Scale != ImminenceScale.Development, true);
                        yield break;
                    }
                    int levels = question.Levels.Count, level = answer.DrawLevel(drawRandom, levels);
                    float magnitude = levels > 1 ? level / (float)(levels - 1) : .5f;
                    Execute(again, magnitude, candidates.Count, detail + " · 크기 " + (level + 1) + "/" + levels);
                    yield break;
                }
            }
            finally { if (epoch == compositionEpoch) applying = false; }
        }

        /// <summary>
        /// The transition of <paramref name="chosen"/> as the world makes it now, or null when it no longer qualifies. A key names one concrete
        /// person, thing or place, so only that subject is tested again: an origin asks its own subject (<see cref="Transition.Recheck"/>) and
        /// costs the same however many candidates exist; a development of an emergency in progress is found among the developments, which
        /// are as many as the emergency has parts, not as many as the station has people and things.
        /// </summary>
        private Transition Fresh(Candidate chosen)
        {
            Transition fresh;
            if (chosen.Transition.Origin) fresh = Stage == Phase.Calm && composedOrigins.Count == 0 ? chosen.Transition.Recheck() : null;
            else
            {
                var developments = new List<Transition>();
                foreach (var _ in DevelopmentSteps(developments)) { }
                fresh = developments.Find(t => t.Key == chosen.Key);
            }
            // 키가 가리키는 대상이 아닌 다른 것이 되살아나면 그 판단은 그것의 판단이 아니다.
            return fresh != null && fresh.Key == chosen.Key ? fresh : null;
        }

        // ── 점검용 현황 ─────────────────────────────────────────────────────

        /// <summary>
        /// The live candidate set in numbers, for smoke checks read by an editor harness (not used by the game): how many origins and
        /// developments are listed, how many origins carry a rating that counts, how many were never asked, the longest anyone has waited
        /// for a rating, and per kind and per zone of the subject how many are listed, rated and never asked and the hazard each carries
        /// (events per second, after the shared budget).
        /// </summary>
        public Dictionary<string, object> CandidateReport()
        {
            float now = session.ShiftSeconds;
            float share = Imminence.OriginShare(JudgedOrigins(now));
            var kinds = new SortedDictionary<string, float[]>(System.StringComparer.Ordinal);
            var zones = new SortedDictionary<string, float[]>(System.StringComparer.Ordinal);
            int origins = 0, developments = 0, rated = 0, neverAsked = 0;
            float longestWait = 0;
            foreach (var candidate in candidates.Values)
            {
                if (!SubjectAlive(candidate)) continue;
                bool origin = candidate.Scale != ImminenceScale.Development;
                bool counts = Counts(candidate, now), asked = !float.IsNegativeInfinity(candidate.AskedAt);
                if (origin) origins++; else developments++;
                if (counts) rated++;
                if (!asked && !candidate.Rated) neverAsked++;
                if (candidate.Rated) longestWait = Mathf.Max(longestWait, now - candidate.JudgedAt);
                float rate = counts ? candidate.Rate * rateScale * (origin ? share : 1f) : 0f;
                Tally(kinds, candidate.Transition.Kind, counts, asked || candidate.Rated, rate);
                Tally(zones, origin ? ZoneOfSubject(candidate.Transition.Subject) : "(development)", counts, asked || candidate.Rated, rate);
            }
            return new Dictionary<string, object>
            {
                ["listed_origins"] = origins, ["listed_developments"] = developments, ["rated_now"] = rated, ["origins_never_asked"] = neverAsked,
                ["longest_rating_age_seconds"] = Mathf.Round(longestWait * 10) / 10f, ["origin_share"] = share, ["max_questions_per_request"] = MaxQuestions,
                ["by_kind"] = Breakdown(kinds), ["by_zone"] = Breakdown(zones),
            };
        }

        private static void Tally(SortedDictionary<string, float[]> groups, string name, bool rated, bool asked, float rate)
        {
            if (!groups.TryGetValue(name, out var tally)) groups[name] = tally = new float[4];
            tally[0]++;
            if (rated) tally[1]++;
            if (!asked) tally[2]++;
            tally[3] += rate;
        }

        private static Dictionary<string, object> Breakdown(SortedDictionary<string, float[]> groups)
        {
            var result = new Dictionary<string, object>();
            foreach (var pair in groups) result[pair.Key] = new Dictionary<string, object> { ["listed"] = (int)pair.Value[0], ["rated"] = (int)pair.Value[1], ["never_asked"] = (int)pair.Value[2], ["events_per_second"] = pair.Value[3] };
            return result;
        }

        /// <summary>The zone a candidate's subject is in ("station" for a cause of the whole station, "train" aboard the KTX set).</summary>
        private string ZoneOfSubject(object subject)
        {
            switch (subject)
            {
                case IncidentDirector _: return "station";
                case Component component: return ZoneName(component.transform.position);
                case StationPoints.Point point: return ZoneName(point.Position);
                case Kitchen kitchen: return ZoneName(kitchen.Centre);
                case TrainService.Car _: return "train";
                default: return "station";
            }
        }

        private string ZoneName(Vector3 position)
        {
            var zone = world.ZoneId(position);
            return zone.Length == 0 ? "(outside every zone)" : zone;
        }

        // ── JEV 에 보이는 상황 ──────────────────────────────────────────────

        private readonly JevWorldInventory worldInventory = new JevWorldInventory();

        /// <summary>
        /// The state JEV rates candidates against: only what bears on the judgment, in words rather than numbers. The hash
        /// covers everything except the clock, so it changes exactly when a rating made earlier may no longer hold.
        /// </summary>
        private Dictionary<string, object> Focus(float now, out int hash)
        {
            var emergencies = new List<object>();
            int uncontrolled = 0;
            foreach (var hazard in HazardRegistry.Active)
            {
                if (!hazard.UnderControl) uncontrolled++;
                if (emergencies.Count < 6) emergencies.Add(new { what = hazard.Label, where = hazard.Where, condition = hazard.State, seen = hazard.Visible });
            }
            var called = new List<string>();
            foreach (var pair in calledBy) if (!arrived.Contains(pair.Key)) called.Add(Responder.AgencyName(pair.Key));
            var onScene = new List<string>();
            foreach (var responder in responders) if (responder.Lead && responder.OnScene) onScene.Add(Responder.AgencyName(responder.Agency));
            bool cordoned = false;
            foreach (var hazard in all) if (hazard.Cordoned) cordoned = true;
            var focus = new Dictionary<string, object>
            {
                ["place"] = "Inside the KORAIL Busan Station building, weekday afternoon. Outdoor squares, platforms, tracks and KTX cars are outside the incident scope.",
                ["world_objects"] = worldInventory.Snapshot(now, world, crowd, hanging, InsideBuilding, e => IndoorSubject(e)),
                ["train"] = TrainWords(),
                ["emergencies_in_progress"] = emergencies,
                ["load"] = uncontrolled == 0 ? "the staff member is not handling any emergency" : uncontrolled == 1 ? "one emergency is in progress" : "more than one emergency is in progress at the same time",
                ["staff_response"] = new
                {
                    staff_member_knows_of_an_emergency = PlayerKnowsIncident, station_office_informed = reported.Count > 0, station_announcement_made = announced,
                    area_cordoned_off = cordoned, fire_alarm_ringing = alarm, train_held_at_platform = holdRequested,
                    agencies_on_the_way = called, agencies_on_scene = onScene,
                    resuscitation_at_a_collapsed_person = ResuscitationWords(),
                },
                ["last_new_emergency"] = lastEmergencyAt < 0 ? "no emergency has happened yet this shift" : now - lastEmergencyAt < 60 ? "a new emergency began moments ago" : now - lastEmergencyAt < 300 ? "a new emergency began a little while ago" : "the last new emergency began a long while ago",
            };
            hash = JsonConvert.SerializeObject(focus).GetHashCode();
            focus["clock"] = session.Clock(now);
            return focus;
        }

        private string TrainWords()
        {
            if (Train == null) return "no train service";
            switch (Train.Stage)
            {
                case TrainService.Phase.Away: return Train.TrackHolds.Count > 0 ? "the train from Seoul is held short of platform 5·6" : "no train at platform 5·6 right now";
                case TrainService.Phase.Arriving: return "the train from Seoul is pulling into platform 5·6";
                case TrainService.Phase.Opening:
                case TrainService.Phase.Alighting: return "the train from Seoul stands at platform 5·6 and passengers are getting off";
                case TrainService.Phase.Turnaround: return "the train stands at platform 5·6 being prepared for the run back to Seoul";
                case TrainService.Phase.Boarding: return "passengers are boarding the train to Seoul at platform 5·6";
                case TrainService.Phase.Closing: return Train.Holds.Count > 0 ? "the departure of the train to Seoul is held at platform 5·6" : "the doors of the train to Seoul at platform 5·6 are about to close";
                default: return "the train to Seoul is leaving platform 5·6";
            }
        }
    }
}
