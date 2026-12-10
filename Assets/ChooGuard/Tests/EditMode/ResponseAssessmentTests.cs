#if UNITY_INCLUDE_TESTS
using System.Linq;
using ChooGuard.App.Fps.Emergency;
using NUnit.Framework;

namespace ChooGuard.Tests.EditMode
{
    public sealed class ResponseAssessmentTests
    {
        static ResponseAssessment Fire(bool withdraw = false)
        {
            var score = new ResponseAssessment(true, true);
            score.Mark(ResponseAction.Aware, 1);
            score.Mark(ResponseAction.Alarm, 2);
            score.Mark(ResponseAction.Report, 3);
            score.Mark(ResponseAction.Dispatch, 3);
            score.Mark(ResponseAction.Evacuate, 4);
            if (withdraw)
            {
                score.Exclude(ResponseAction.Pin, "대피 전환");
                score.Mark(ResponseAction.Withdraw, 5);
            }
            else
            {
                score.Mark(ResponseAction.Pin, 5);
                score.Mark(ResponseAction.SprayStarted, 6);
                score.Mark(ResponseAction.Suppress, 8);
            }
            score.Mark(ResponseAction.Handover, 20);
            return score;
        }
        [TestCase(true)] [TestCase(false)]
        public void UnperformedCaseStartsAtZero(bool fire)
        {
            var score = new ResponseAssessment(fire, false);
            Assert.That(score.Score, Is.Zero);
            Assert.That(score.Done, Is.Zero);
            Assert.That(score.CriticalStatus, Does.Contain("미완료"));
        }
        [TestCase(true)] [TestCase(false)]
        public void CorrectFireAndSafeWithdrawalCanBothComplete(bool withdraw)
        {
            var score = Fire(withdraw);
            Assert.That(score.Score, Is.EqualTo(100));
            Assert.That(score.Done, Is.EqualTo(score.Total));
            Assert.That(score.Performance, Is.EqualTo(50).Within(.001));
        }
        [Test]
        public void FullCardiacProcedureEarnsFullScore()
        {
            var score = new ResponseAssessment(false, false);
            var actions = new[] { ResponseAction.Aware, ResponseAction.Response, ResponseAction.Help, ResponseAction.Breathing,
                ResponseAction.Compressions, ResponseAction.Delivered, ResponseAction.Power, ResponseAction.Pads,
                ResponseAction.Clear, ResponseAction.Decision, ResponseAction.Resume, ResponseAction.Handover };
            for (int i = 0; i < actions.Length; i++) score.Mark(actions[i], i);
            Assert.That(score.Score, Is.EqualTo(100));
        }
        [Test]
        public void UninstalledCallPointIsExcludedWithoutPretendingItWasPressed()
        {
            var score = new ResponseAssessment(true, false);
            score.Exclude(ResponseAction.Alarm, "현재 장면에 조작 가능한 발신기가 없음");
            score.Mark(ResponseAction.Aware, 0);
            score.Mark(ResponseAction.Report, 1); score.Mark(ResponseAction.Dispatch, 1);
            score.Mark(ResponseAction.Evacuate, 2); score.Mark(ResponseAction.Pin, 3);
            score.Mark(ResponseAction.SprayStarted, 4); score.Mark(ResponseAction.Suppress, 5);
            score.Mark(ResponseAction.Handover, 6);
            Assert.That(score.Score, Is.EqualTo(100));
            Assert.That(score.Done, Is.EqualTo(score.Total));
            Assert.That(score.Has(ResponseAction.Alarm), Is.False);
            Assert.That(score.Mark(ResponseAction.Alarm, 7), Is.False);
        }
        [Test]
        public void LatePrerequisiteCannotRepairFirstSprayEvenInTheSameFrame()
        {
            var score = new ResponseAssessment(true, false);
            score.Mark(ResponseAction.Aware, 0);
            score.Mark(ResponseAction.SprayStarted, 1);
            score.Mark(ResponseAction.Report, 1);
            score.Mark(ResponseAction.Dispatch, 1);
            score.Mark(ResponseAction.Evacuate, 1);
            score.Mark(ResponseAction.Suppress, 4);
            score.Mark(ResponseAction.Handover, 5);
            Assert.That(score.OrderPoints, Is.EqualTo(10));
            score.Mark(ResponseAction.SprayStarted, 6);
            Assert.That(score.OrderPoints, Is.EqualTo(10));
            Assert.That(score.Report(), Does.Contain("위반 · 신고 후 초기 대응"));
        }
        [Test]
        public void WithdrawingAfterUnsafeSprayDoesNotEraseItsOrderViolation()
        {
            var score = new ResponseAssessment(true, true);
            score.Mark(ResponseAction.SprayStarted, 0);
            score.Mark(ResponseAction.Report, 1);
            score.Mark(ResponseAction.Dispatch, 1);
            score.Mark(ResponseAction.Evacuate, 2);
            score.Mark(ResponseAction.Withdraw, 3);
            score.Mark(ResponseAction.Handover, 4);
            Assert.That(score.OrderPoints, Is.EqualTo(10));
        }
        [Test]
        public void DelaysHavePartialCreditWithoutAwardingUnperformedActions()
        {
            var score = new ResponseAssessment(true, false);
            score.Mark(ResponseAction.Aware, 10);
            score.Mark(ResponseAction.Report, 100); // 90s: half of this ten-point target.
            score.Mark(ResponseAction.Dispatch, 100);
            Assert.That(score.TimePoints, Is.EqualTo(5));
            Assert.That(score.Performance, Is.EqualTo(10));
            Assert.That(score.Duration(ResponseAction.Aware, ResponseAction.Report), Is.EqualTo(90));
        }
        [Test]
        public void DuplicateActionsAndSafetyWarningsCannotBeFarmed()
        {
            var score = Fire();
            score.Unsafe("안전 위반"); score.Unsafe("안전 위반");
            score.Mark(ResponseAction.Report, 100);
            Assert.That(score.Score, Is.EqualTo(85));
            Assert.That(score.SafetyViolations.Count, Is.EqualTo(1));
            Assert.That(score.CriticalStatus, Does.Contain("안전 위반"));
        }
        [Test]
        public void FrozenResultsRejectNewActionsExclusionsAndWarnings()
        {
            var score = Fire(); score.Freeze();
            var before = score.ToJson().ToString();
            score.Unsafe("늦은 이벤트"); score.Exclude(ResponseAction.Handover, "늦은 취소");
            score.Mark(ResponseAction.Help, 200);
            Assert.That(score.ToJson().ToString(), Is.EqualTo(before));
        }
        [Test]
        public void CardiacOrderAndTimingAreNotGrantedForReversedActions()
        {
            var score = new ResponseAssessment(false, false);
            score.Mark(ResponseAction.Compressions, 1);
            score.Mark(ResponseAction.Breathing, 2);
            score.Mark(ResponseAction.Help, 3);
            score.Mark(ResponseAction.Response, 4);
            Assert.That(score.OrderPoints, Is.Zero);
            Assert.That(score.TimePoints, Is.Zero);
            Assert.That(score.Duration(ResponseAction.Breathing, ResponseAction.Compressions), Is.Null);
        }
        [Test]
        public void InapplicableTreatmentRemainsVisibleAndDoesNotCountAsCompletion()
        {
            var score = new ResponseAssessment(false, false);
            score.Mark(ResponseAction.Response, 0);
            score.Exclude(ResponseAction.Compressions, "정상 호흡 회복");
            Assert.That(score.Done, Is.EqualTo(1));
            Assert.That(score.Total, Is.EqualTo(10));
            Assert.That(score.Report(), Does.Contain("해당 없음: 정상 호흡 회복"));
            Assert.That(score.Items.Sum(i => i.Weight), Is.EqualTo(50));
        }
    }
}
#endif
