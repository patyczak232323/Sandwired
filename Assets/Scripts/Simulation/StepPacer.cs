using System;

namespace DLS.Simulation
{
	// Keeps the simulation at its target speed without keeping a processor core busy.
	//
	// At a few thousand steps per second the wait after each step is shorter than a thread can
	// sleep. Steps therefore run one after another until they are a little ahead of time, and
	// then the thread sleeps for all of it at once.
	public sealed class StepPacer
	{
		// The shortest sleep worth asking for.
		const double MinSleepMs = 1;
		// Lateness that is made up for, such as a sleep that took longer than asked. After more
		// than that (a circuit that is too slow, a pause) time goes on from now.
		const double MaxBehindMs = 20;

		double aheadMs;

		public void Reset() => aheadMs = 0;

		// Call after steps that should take dueMs, with the time since the last call. Returns how
		// long to sleep; that time counts towards the next call. 0: go on at once.
		public int Next(double dueMs, double elapsedMs)
		{
			aheadMs = Math.Max(aheadMs + dueMs - elapsedMs, -MaxBehindMs);
			return aheadMs < MinSleepMs ? 0 : (int)Math.Min(aheadMs, int.MaxValue);
		}
	}
}
