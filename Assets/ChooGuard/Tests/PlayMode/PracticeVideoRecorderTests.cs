#if UNITY_INCLUDE_TESTS
using System;
using System.IO;
using NUnit.Framework;

namespace ChooGuard.Tests.PlayMode
{
    public sealed class PracticeVideoRecorderTests
    {
        [Test]
        public void RepeatedTakesPreserveLegacyFilesAndEarlierFrames()
        {
            var scenario = Directory.CreateDirectory(Path.Combine(Path.GetTempPath(), "chooguard-video-" + Guid.NewGuid().ToString("N")));
            try
            {
                string legacy = Path.Combine(scenario.FullName, "events.txt");
                File.WriteAllText(legacy, "previous recording");

                string first = PracticeVideoRecorder.CreateTakeDirectory(scenario.FullName);
                string frame = Path.Combine(first, "f00000.jpg");
                File.WriteAllBytes(frame, new byte[] { 1, 2, 3 });
                string second = PracticeVideoRecorder.CreateTakeDirectory(scenario.FullName);

                Assert.That(first, Is.Not.EqualTo(second));
                Assert.That(Directory.GetParent(first).FullName, Is.EqualTo(scenario.FullName));
                Assert.That(Directory.GetParent(second).FullName, Is.EqualTo(scenario.FullName));
                Assert.That(Directory.GetFileSystemEntries(second), Is.Empty);
                Assert.That(File.ReadAllBytes(frame), Is.EqualTo(new byte[] { 1, 2, 3 }));
                Assert.That(File.ReadAllText(legacy), Is.EqualTo("previous recording"));
            }
            finally
            {
                scenario.Delete(true);
            }
        }
    }
}
#endif
