using System;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading;
using DLS.Game.Updates;
using NUnit.Framework;

namespace DLS.Tests
{
	public class UpdateTests
	{
		const string ReleaseJson = @"{
  ""tag_name"": ""v0.5.0"",
  ""html_url"": ""https://github.com/patyczak232323/Sandwired/releases/tag/v0.5.0"",
  ""assets"": [
    { ""name"": ""Sandwired-Windows-x64.zip"", ""size"": 52000000, ""browser_download_url"": ""https://github.com/patyczak232323/Sandwired/releases/download/v0.5.0/Sandwired-Windows-x64.zip"" },
    { ""name"": ""Sandwired-Linux-x86_64.zip"", ""size"": 61000000, ""browser_download_url"": ""https://github.com/patyczak232323/Sandwired/releases/download/v0.5.0/Sandwired-Linux-x86_64.zip"" },
    { ""name"": ""Sandwired-Android-arm64.apk"", ""size"": 40000000, ""browser_download_url"": ""https://github.com/patyczak232323/Sandwired/releases/download/v0.5.0/Sandwired-Android-arm64.apk"" }
  ]
}";

		[Test]
		public void ParsesTheLatestRelease()
		{
			ReleaseInfo release = ReleaseInfo.Parse(ReleaseJson);
			Assert.AreEqual("v0.5.0", release.Tag);
			Assert.AreEqual("0.5.0", release.Version);
			Assert.IsTrue(release.IsNewerThan("0.4.0"));
			Assert.IsFalse(release.IsNewerThan("0.5.0"));

			Assert.IsTrue(release.TryGetAsset(UpdatePlatform.Windows, out string url, out long size));
			StringAssert.EndsWith("/Sandwired-Windows-x64.zip", url);
			Assert.AreEqual(52000000, size);
			Assert.IsTrue(release.TryGetAsset(UpdatePlatform.Android, out url, out _));
			StringAssert.EndsWith(".apk", url);
			Assert.IsFalse(release.TryGetAsset(UpdatePlatform.Other, out _, out _));
		}

		[Test]
		public void ReadsTheSha256DigestOfAssets()
		{
			string hex = new string('a', 32) + new string('0', 32);
			ReleaseInfo release = ReleaseInfo.Parse(@"{ ""tag_name"": ""v1.0.0"", ""assets"": [
  { ""name"": ""Sandwired-Linux-x86_64.zip"", ""size"": 3, ""digest"": ""sha256:" + hex.ToUpperInvariant() + @""", ""browser_download_url"": ""https://example.invalid/l.zip"" },
  { ""name"": ""Sandwired-Windows-x64.zip"", ""size"": 3, ""digest"": ""sha256:nothex"", ""browser_download_url"": ""https://example.invalid/w.zip"" },
  { ""name"": ""Sandwired-Android-arm64.apk"", ""size"": 3, ""browser_download_url"": ""https://example.invalid/a.apk"" }
] }");

			Assert.IsTrue(release.TryGetSha256(UpdatePlatform.Linux, out string sha256));
			Assert.AreEqual(hex, sha256);
			Assert.IsFalse(release.TryGetSha256(UpdatePlatform.Windows, out _));
			Assert.IsFalse(release.TryGetSha256(UpdatePlatform.Android, out _));
		}

		[Test]
		public void ReleaseWithoutAssetsHasNothingToDownload()
		{
			ReleaseInfo release = ReleaseInfo.Parse(@"{ ""tag_name"": ""v1.0.0"" }");
			Assert.IsFalse(release.TryGetAsset(UpdatePlatform.Linux, out _, out _));
			Assert.AreEqual(ReleaseInfo.ReleasesPageUrl, release.PageUrl);
		}

		[TestCase("0.4.1", "0.4.0", 1)]
		[TestCase("0.10.0", "0.9.9", 1)]
		[TestCase("1.0", "1.0.0", 0)]
		[TestCase("v0.4.0", "0.4.0", 0)]
		[TestCase("0.5.0-beta", "0.5.0", -1)]
		[TestCase("0.5.0-beta", "0.4.9", 1)]
		[TestCase("0.4.0", "0.5.0", -1)]
		public void ComparesVersions(string a, string b, int expected)
		{
			Assert.AreEqual(expected, System.Math.Sign(ReleaseInfo.CompareVersions(a, b)));
		}

		[Test]
		public void AssetNamesMatchTheReleaseWorkflow()
		{
			string workflow = System.IO.File.ReadAllText(System.IO.Path.Combine(UnityEngine.Application.dataPath, "..", ".github", "workflows", "release.yml"));
			foreach (UpdatePlatform platform in new[] { UpdatePlatform.Windows, UpdatePlatform.Linux, UpdatePlatform.Android })
			{
				StringAssert.Contains(ReleaseInfo.AssetName(platform), workflow, platform.ToString());
			}
		}

		[Test]
		public void LinuxScriptWaitsCopiesAndRestarts()
		{
			string script = UpdateInstallScript.Create(UpdatePlatform.Linux, 4242, "/tmp/up/files", "/tmp/up", "/opt/Sandwired it's $(x)", "Sandwired");
			StringAssert.StartsWith("#!/bin/sh\n", script);
			StringAssert.Contains("while kill -0 4242", script);
			StringAssert.Contains("cp -R '/tmp/up/files/.' '/opt/Sandwired it'\\''s $(x)'", script);
			StringAssert.Contains("chmod +x '/opt/Sandwired it'\\''s $(x)/Sandwired'", script);
			StringAssert.Contains("rm -rf '/tmp/up'", script);
			// A failed copy leaves the marker and starts the installed version again.
			StringAssert.Contains(": > '/tmp/up/" + UpdateInstallScript.FailedMarker + "'", script);
			// Paths only ever appear in single quotes, so nothing in them is expanded.
			StringAssert.DoesNotContain("\"", script);
		}

		[Test]
		public void WindowsScriptWaitsCopiesAndRestarts()
		{
			string script = UpdateInstallScript.Create(UpdatePlatform.Windows, 4242, @"C:\Temp\up\files", @"C:\Temp\up", @"C:\Games\Sandwired", "Sandwired.exe");
			StringAssert.Contains("PID eq 4242", script);
			StringAssert.Contains(@"robocopy ""C:\Temp\up\files"" ""C:\Games\Sandwired"" /E", script);
			StringAssert.Contains(@"start """" ""C:\Games\Sandwired\Sandwired.exe""", script);
			StringAssert.Contains(@"type nul > ""C:\Temp\up\" + UpdateInstallScript.FailedMarker + @"""", script);
			StringAssert.DoesNotContain("pause", script);
			StringAssert.DoesNotContain("\r\r", script);
			StringAssert.Contains("\r\n", script);
			Assert.Throws<System.ArgumentException>(() => UpdateInstallScript.Create(UpdatePlatform.Windows, 1, @"C:\%TEMP%", @"C:\x", @"C:\y", "a.exe"));
		}
		[Test]
		public void LaunchCommandsQuotePathsAndRejectUnsafeOnes()
		{
			string linux = UpdateLauncher.BuildLinuxCommand("/tmp/up it's/install-update.sh");
			StringAssert.Contains("nohup /bin/sh '/tmp/up it'\\''s/install-update.sh' >/dev/null 2>&1 &", linux);

			string windows = UpdateLauncher.BuildWindowsCommandLine(@"C:\Temp\up dates\install-update.cmd", @"C:\Windows\System32\cmd.exe");
			Assert.AreEqual("\"C:\\Windows\\System32\\cmd.exe\" /d /s /c \"\"C:\\Temp\\up dates\\install-update.cmd\"\"", windows);

			Assert.Throws<ArgumentException>(() => UpdateLauncher.BuildLinuxCommand("/tmp/a\nb"));
			Assert.Throws<ArgumentException>(() => UpdateLauncher.BuildWindowsCommandLine("C:\\a\"b\\x.cmd", "cmd.exe"));
			Assert.Throws<ArgumentException>(() => UpdateLauncher.BuildWindowsCommandLine("C:\\x\\y.cmd", "cmd\"exe"));
		}

		[Test]
		public void LinuxScriptStartsInTheBackground()
		{
			if (!RuntimeInformation.IsOSPlatform(OSPlatform.Linux)) Assert.Ignore("Linux only");
			string dir = Path.Combine(Path.GetTempPath(), "sandwired-launcher-test-" + Guid.NewGuid().ToString("N"));
			Directory.CreateDirectory(dir);
			string marker = Path.Combine(dir, "started");
			string script = Path.Combine(dir, "start.sh");
			File.WriteAllText(script, "#!/bin/sh\nprintf started > '" + marker.Replace("'", "'\\''") + "'\n");
			try
			{
				UpdateLauncher.LaunchScript(UpdatePlatform.Linux, script);
				for (int i = 0; i < 50 && !File.Exists(marker); i++) Thread.Sleep(100);
				Assert.IsTrue(File.Exists(marker), "The update script did not start");
			}
			finally
			{
				Directory.Delete(dir, true);
			}
		}

		[Test]
		public void CurrentProcessIdComesFromTheOperatingSystem()
		{
			UpdatePlatform platform = RuntimeInformation.IsOSPlatform(OSPlatform.Windows) ? UpdatePlatform.Windows
				: RuntimeInformation.IsOSPlatform(OSPlatform.Linux) ? UpdatePlatform.Linux
				: UpdatePlatform.Other;
			Assert.AreEqual(System.Diagnostics.Process.GetCurrentProcess().Id, UpdateLauncher.CurrentProcessId(platform));
		}

	}
}
