using DLS.Simulation;
using NUnit.Framework;

namespace DLS.Tests
{
	[TestFixture]
	public class StepPacerTests
	{
		// Runs steps of workMs each and sleeps that take oversleepMs longer than asked.
		static (double stepsPerSecond, double busyShare) Run(double target, double workMs, double oversleepMs, double seconds)
		{
			StepPacer pacer = new();
			double now = 0, busy = 0, last = 0;
			int steps = 0;
			while (now < seconds * 1000)
			{
				now += workMs;
				busy += workMs;
				steps++;
				int sleep = pacer.Next(1000 / target, now - last);
				last = now;
				if (sleep > 0) now += sleep + oversleepMs;
			}

			return (steps / seconds, busy / now);
		}

		[TestCase(2)]
		[TestCase(1000)]
		[TestCase(4000)]
		[TestCase(100000)]
		public void KeepsTheTargetAndSleepsTheRestOfTheTime(double target)
		{
			const double workMs = 0.002;
			(double stepsPerSecond, double busyShare) = Run(target, workMs, 0.1, 10);
			Assert.That(stepsPerSecond, Is.EqualTo(target).Within(1).Percent);
			Assert.That(busyShare, Is.EqualTo(target * workMs / 1000).Within(0.01));
		}

		[Test]
		public void NeverSleepsWhenTheCircuitIsTooSlow()
		{
			(double stepsPerSecond, double busyShare) = Run(4000, 1, 0, 5);
			Assert.That(stepsPerSecond, Is.EqualTo(1000).Within(1).Percent);
			Assert.That(busyShare, Is.EqualTo(1).Within(0.001));
		}

		[Test]
		public void ALongBreakIsNotMadeUpFor()
		{
			StepPacer pacer = new();
			pacer.Next(1, 5000);
			int stepsAtOnce = 0;
			while (pacer.Next(1, 0) == 0) stepsAtOnce++;
			Assert.That(stepsAtOnce, Is.LessThan(25));
		}
	}
}
