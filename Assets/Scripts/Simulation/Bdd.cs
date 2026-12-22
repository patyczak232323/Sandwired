using System;
using Unity.IL2CPP.CompilerServices;

namespace DLS.Simulation
{
	// Boolean functions as reduced ordered decision diagrams: equal functions are the same
	// number, and 0 and 1 are the constants.
	[Il2CppSetOption(Option.NullChecks, false), Il2CppSetOption(Option.ArrayBoundsChecks, false)]
	internal sealed class Bdd
	{
		int[] variable = new int[1024];
		int[] low = new int[1024];
		int[] high = new int[1024];
		// Functions with the same hash, from heads on; 0 ends the chain.
		int[] chain = new int[1024];
		int[] heads = new int[1024];
		// Results of Nand that were needed lately.
		const int CacheBits = 14;
		readonly ulong[] cacheKey = new ulong[1 << CacheBits];
		readonly int[] cacheValue = new int[1 << CacheBits];
		int limit = int.MaxValue;

		public int Count { get; private set; }
		// Set when there were too many functions; what was computed since Allow is wrong.
		public bool Failed { get; private set; }

		public Bdd() => Clear();

		public void Clear()
		{
			Count = 2;
			variable[0] = variable[1] = int.MaxValue;
			Array.Clear(heads, 0, heads.Length);
			Array.Clear(cacheKey, 0, cacheKey.Length);
			Failed = false;
		}

		public void Allow(int more)
		{
			limit = Count + more;
			Failed = false;
		}

		public int VariableOf(int f) => variable[f];
		public int Low(int f) => low[f];
		public int High(int f) => high[f];
		public int Variable(int v) => Make(v, 0, 1);
		public int Not(int f) => Nand(f, f);
		public int And(int a, int b) => Not(Nand(a, b));
		public int Or(int a, int b) => Nand(Not(a), Not(b));

		// The function that f is when a variable has this value.
		public int With(int f, int v, bool value)
		{
			if (variable[f] > v) return f;
			if (variable[f] == v) return value ? high[f] : low[f];
			return Make(variable[f], With(low[f], v, value), With(high[f], v, value));
		}

		int Bucket(int v, int l, int h)
		{
			uint hash = unchecked((uint)v * 0x9E3779B1u ^ (uint)l * 0x85EBCA77u ^ (uint)h * 0xC2B2AE3Du);
			return (int)((hash ^ (hash >> 15)) & (uint)(heads.Length - 1));
		}

		int Make(int v, int l, int h)
		{
			if (l == h) return l;
			for (int f = heads[Bucket(v, l, h)]; f != 0; f = chain[f])
			{
				if (variable[f] == v && low[f] == l && high[f] == h) return f;
			}
			if (Count >= limit)
			{
				Failed = true;
				return 0;
			}

			if (Count == variable.Length) Grow();
			int added = Count++;
			variable[added] = v;
			low[added] = l;
			high[added] = h;
			int bucket = Bucket(v, l, h);
			chain[added] = heads[bucket];
			heads[bucket] = added;
			return added;
		}

		void Grow()
		{
			int size = variable.Length * 2;
			Array.Resize(ref variable, size);
			Array.Resize(ref low, size);
			Array.Resize(ref high, size);
			Array.Resize(ref chain, size);
			heads = new int[size];
			for (int f = 2; f < Count; f++)
			{
				int bucket = Bucket(variable[f], low[f], high[f]);
				chain[f] = heads[bucket];
				heads[bucket] = f;
			}
		}

		public int Nand(int a, int b)
		{
			if (a == 0 || b == 0) return 1;
			if (a == 1) a = b;
			else if (b == 1) b = a;
			if (a == 1 || Failed) return 0;
			if (a > b) (a, b) = (b, a);

			ulong key = ((ulong)(uint)a << 32) | (uint)b;
			int entry = (int)(unchecked(key * 0x9E3779B97F4A7C15UL) >> (64 - CacheBits));
			if (cacheKey[entry] == key) return cacheValue[entry];

			int v = Math.Min(variable[a], variable[b]);
			int l = Nand(variable[a] == v ? low[a] : a, variable[b] == v ? low[b] : b);
			int h = Nand(variable[a] == v ? high[a] : a, variable[b] == v ? high[b] : b);
			int result = Make(v, l, h);
			if (Failed) return 0;
			cacheKey[entry] = key;
			cacheValue[entry] = result;
			return result;
		}
	}
}
