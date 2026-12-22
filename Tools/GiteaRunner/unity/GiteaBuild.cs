using System;
using System.IO;
using System.Linq;
using UnityEditor;
using UnityEditor.Build;
using UnityEditor.Build.Reporting;
using UnityEngine;

// Builds the player for the Gitea workflow (.gitea/workflows/unity-build.yml), which copies this
// file into Assets/Editor. The target comes from -buildTarget, the output path from BUILD_OUTPUT.
public static class GiteaBuild
{
	public static void Build()
	{
		BuildTarget target = EditorUserBuildSettings.activeBuildTarget;

		if (target == BuildTarget.StandaloneLinux64)
		{
			// Machine code instead of Mono's JIT, as in the release: the simulation runs about twice as fast.
			PlayerSettings.SetScriptingBackend(NamedBuildTarget.Standalone, ScriptingImplementation.IL2CPP);
			PlayerSettings.SetIl2CppCompilerConfiguration(NamedBuildTarget.Standalone, Il2CppCompilerConfiguration.Master);
			PlayerSettings.SetIl2CppCodeGeneration(NamedBuildTarget.Standalone, Il2CppCodeGeneration.OptimizeSpeed);
		}

		if (target == BuildTarget.Android)
		{
			EditorUserBuildSettings.buildAppBundle = false;
			PlayerSettings.Android.bundleVersionCode = int.Parse(Required("ANDROID_VERSION_CODE"));
			PlayerSettings.Android.useCustomKeystore = true;
			PlayerSettings.Android.keystoreName = Required("ANDROID_KEYSTORE_FILE");
			PlayerSettings.Android.keystorePass = Required("ANDROID_KEYSTORE_PASS");
			PlayerSettings.Android.keyaliasName = Required("ANDROID_KEYALIAS_NAME");
			PlayerSettings.Android.keyaliasPass = Required("ANDROID_KEYALIAS_PASS");
		}

		string output = Required("BUILD_OUTPUT");
		Directory.CreateDirectory(Path.GetDirectoryName(output));

		BuildReport report = BuildPipeline.BuildPlayer(new BuildPlayerOptions
		{
			scenes = EditorBuildSettings.scenes.Where(s => s.enabled).Select(s => s.path).ToArray(),
			locationPathName = output,
			target = target,
			targetGroup = BuildPipeline.GetBuildTargetGroup(target),
			options = BuildOptions.None
		});

		BuildSummary summary = report.summary;
		Debug.Log($"GiteaBuild: {summary.result}, {summary.totalErrors} errors, {summary.totalSize / (1024 * 1024)} MB, {summary.totalTime}");
		EditorApplication.Exit(summary.result == BuildResult.Succeeded ? 0 : 1);
	}

	static string Required(string name)
	{
		string value = Environment.GetEnvironmentVariable(name);
		if (string.IsNullOrEmpty(value)) throw new BuildFailedException($"{name} is not set");
		return value;
	}
}
