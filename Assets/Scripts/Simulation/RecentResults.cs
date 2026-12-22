using System;
using Unity.IL2CPP.CompilerServices;

namespace DLS.Simulation
{
	// What a chip without memory gave for its latest inputs, shared by all copies of the chip.
	//
	// Control logic has far too many inputs for a table of every case, but sees the same few
	// hundred cases over and over. Its outputs depend on nothing but the inputs, and those are
	// compared in full, so a result found here is the one its gates would give.
	[Il2CppSetOption(Option.NullChecks, false), Il2CppSetOption(Option.ArrayBoundsChecks, false)]
	internal sealed class RecentResults
	{
		const int EntryBits = 12;
		// After this many lookups it is decided whether they were worth it. If fewer than a
		// quarter had a result, the next ones are left out: longer each time.
		const int TrialLookups = 4096;
		const int MaxPause = 1 << 22;

		readonly int inputCount;
		readonly int outputCount;
		readonly int stride;
		// Per entry: whether it is in use, the inputs, the outputs.
		uint[] entries;

		int lookups;
		int found;
		int pause;
		int nextPause = TrialLookups * 4;

		public RecentResults(int inputCount, int outputCount)
		{
			this.inputCount = inputCount;
			this.outputCount = outputCount;
			stride = 1 + inputCount + outputCount;
		}

		// Whether to look for a result at all.
		public bool Worthwhile()
		{
			if (pause > 0)
			{
				pause--;
				return false;
			}

			if (lookups == TrialLookups)
			{
				bool worthIt = found >= TrialLookups / 4;
				lookups = found = 0;
				if (!worthIt)
				{
					pause = nextPause;
					nextPause = Math.Min(nextPause * 2, MaxPause);
					return false;
				}
			}

			return true;
		}

		// Reads the outputs for these inputs. False if they are not there; entry is then where
		// Add puts them.
		public bool TryGet(uint[] inputs, uint[] outputs, out int entry)
		{
			entries ??= new uint[stride << EntryBits];
			uint[] all = entries;
			uint hash = 0;
			for (int i = 0; i < inputCount; i++)
			{
				hash = unchecked((hash ^ inputs[i]) * 0x9E3779B1u);
				hash ^= hash >> 15;
			}
			entry = (int)(hash & ((1u << EntryBits) - 1)) * stride;

			lookups++;
			if (all[entry] == 0) return false;
			int at = entry + 1;
			for (int i = 0; i < inputCount; i++)
			{
				if (all[at + i] != inputs[i]) return false;
			}
			at += inputCount;
			for (int i = 0; i < outputCount; i++) outputs[i] = all[at + i];
			found++;
			return true;
		}

		public void Add(int entry, uint[] inputs, uint[] outputs)
		{
			entries[entry] = 1;
			Array.Copy(inputs, 0, entries, entry + 1, inputCount);
			Array.Copy(outputs, 0, entries, entry + 1 + inputCount, outputCount);
		}
	}
}
