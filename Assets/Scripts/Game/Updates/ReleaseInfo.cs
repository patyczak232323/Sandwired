using System;
using System.Collections.Generic;
using System.Globalization;
using Newtonsoft.Json.Linq;

namespace DLS.Game.Updates
{
	public enum UpdatePlatform
	{
		Windows,
		Linux,
		Android,
		Other
	}

	// The latest Sandwired release on GitHub, read from the releases API
	// (https://api.github.com/repos/<owner>/<repo>/releases/latest).
	public sealed class ReleaseInfo
	{
		public const string Repository = "patyczak232323/Sandwired";
		public const string LatestReleaseApiUrl = "https://api.github.com/repos/" + Repository + "/releases/latest";
		public const string ReleasesPageUrl = "https://github.com/" + Repository + "/releases/latest";

		public string Tag;
		public string Version; // tag without the leading 'v'
		public string PageUrl;
		public readonly Dictionary<string, (string url, long size)> Assets = new(StringComparer.Ordinal);

		// SHA-256 of each asset (lowercase hex), from the "digest" field GitHub adds to release
		// assets ("sha256:<hex>"). Releases published before GitHub added it have none.
		public readonly Dictionary<string, string> Sha256 = new(StringComparer.Ordinal);

		// The game was called JANGS up to 1.1.0, and a desktop install whose player still has
		// that name looks for files with it. Releases no longer carry such copies.
		public const string LegacyName = "JANGS";

		// File names of the release assets, as published by .github/workflows/release.yml.
		public static string AssetName(UpdatePlatform platform, bool legacyInstall = false)
		{
			string name = legacyInstall ? LegacyName : "Sandwired";
			return platform switch
			{
				UpdatePlatform.Windows => name + "-Windows-x64.zip",
				UpdatePlatform.Linux => name + "-Linux-x86_64.zip",
				UpdatePlatform.Android => "Sandwired-Android-arm64.apk",
				_ => null
			};
		}

		public static ReleaseInfo Parse(string json)
		{
			JObject root = JObject.Parse(json);
			string tag = (string)root["tag_name"];
			if (string.IsNullOrWhiteSpace(tag)) throw new FormatException("The release has no tag.");

			ReleaseInfo release = new()
			{
				Tag = tag,
				Version = tag.TrimStart('v', 'V'),
				PageUrl = (string)root["html_url"] ?? ReleasesPageUrl
			};

			if (root["assets"] is JArray assets)
			{
				foreach (JToken asset in assets)
				{
					string name = (string)asset["name"];
					string url = (string)asset["browser_download_url"];
					if (string.IsNullOrEmpty(name) || string.IsNullOrEmpty(url)) continue;
					release.Assets[name] = (url, (long?)asset["size"] ?? 0);
					if (TryParseSha256((string)asset["digest"], out string sha256)) release.Sha256[name] = sha256;
				}
			}

			return release;
		}

		public bool TryGetAsset(UpdatePlatform platform, out string url, out long size, bool legacyInstall = false)
		{
			url = null;
			size = 0;
			string name = AssetName(platform, legacyInstall);
			if (name == null || !Assets.TryGetValue(name, out (string url, long size) asset)) return false;
			(url, size) = asset;
			return true;
		}

		public bool TryGetSha256(UpdatePlatform platform, out string sha256, bool legacyInstall = false)
		{
			sha256 = null;
			string name = AssetName(platform, legacyInstall);
			return name != null && Sha256.TryGetValue(name, out sha256);
		}

		static bool TryParseSha256(string digest, out string sha256)
		{
			sha256 = null;
			const string prefix = "sha256:";
			if (digest == null || !digest.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)) return false;
			string hex = digest.Substring(prefix.Length).Trim().ToLowerInvariant();
			if (hex.Length != 64) return false;
			foreach (char c in hex)
			{
				if (!(c is >= '0' and <= '9' or >= 'a' and <= 'f')) return false;
			}

			sha256 = hex;
			return true;
		}

		public bool IsNewerThan(string currentVersion) => CompareVersions(Version, currentVersion) > 0;

		// Compares dotted version numbers ("0.10.0" > "0.9.3"). A pre-release suffix
		// ("0.5.0-beta") sorts before the release itself.
		public static int CompareVersions(string a, string b)
		{
			(int[] numbersA, string suffixA) = Split(a);
			(int[] numbersB, string suffixB) = Split(b);

			for (int i = 0; i < Math.Max(numbersA.Length, numbersB.Length); i++)
			{
				int x = i < numbersA.Length ? numbersA[i] : 0;
				int y = i < numbersB.Length ? numbersB[i] : 0;
				if (x != y) return x.CompareTo(y);
			}

			if (suffixA.Length == 0 || suffixB.Length == 0) return suffixB.Length.CompareTo(suffixA.Length) switch { > 0 => 1, < 0 => -1, _ => 0 };
			return string.CompareOrdinal(suffixA, suffixB);
		}

		static (int[] numbers, string suffix) Split(string version)
		{
			version = (version ?? string.Empty).Trim().TrimStart('v', 'V');
			int dash = version.IndexOfAny(new[] { '-', '+' });
			string suffix = dash >= 0 ? version.Substring(dash + 1) : string.Empty;
			string[] parts = (dash >= 0 ? version.Substring(0, dash) : version).Split('.');

			int[] numbers = new int[parts.Length];
			for (int i = 0; i < parts.Length; i++)
			{
				int.TryParse(parts[i], NumberStyles.None, CultureInfo.InvariantCulture, out numbers[i]);
			}

			return (numbers, suffix);
		}
	}
}
