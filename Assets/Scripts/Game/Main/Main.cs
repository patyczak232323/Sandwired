using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using DLS.Description;
using DLS.Game.Updates;
using DLS.Graphics;
using DLS.SaveSystem;
using UnityEngine;

namespace DLS.Game
{
	public static class Main
	{
		public static readonly Version DLSVersion = new(2, 1, 6);
		public static readonly Version DLSVersion_EarliestCompatible = new(2, 0, 0);
		public const string LastUpdatedString = "5 May 2025";

		// Sandwired application branding/version. Keep DLSVersion above for legacy project-format compatibility.
		public const string SandwiredVersion = "1.3.3";
		public const string SandwiredLastUpdatedString = "26 Dec 2026";
		public static AppSettings ActiveAppSettings;

		public static Project ActiveProject { get; private set; }

		public static Vector2Int FullScreenResolution => new(Display.main.systemWidth, Display.main.systemHeight);
		public static AudioState audioState;

		public static void Init(AudioState audioState)
		{
			SavePaths.MigrateLegacyDataIfNeeded();
			SavePaths.EnsureDirectoryExists(SavePaths.ProjectsPath);
			SaveAndApplyAppSettings(Loader.LoadAppSettings());
			InstallBundledProjects();
			LegacyGlobalChipMigration.MigrateAll();
			Cloud.Init();
			if (!ActiveAppSettings.DisableUpdateCheck) AppUpdater.Check();
			Main.audioState = audioState;
			SpeedTest.StartFromCommandLine();
		}

		// Copies the example projects that come with Sandwired (Assets/Resources/BundledProjects)
		// into the projects folder the first time this version runs, and brings examples from an
		// older version up to date (see BundledProjectInstaller.Update).
		static void InstallBundledProjects()
		{
			List<string> installed = new(ActiveAppSettings.InstalledBundledProjects ?? Array.Empty<string>());
			bool changed = false;

			foreach (string name in BundledProjectInstaller.ProjectNames)
			{
				try
				{
					if (!ReadBundledProject(name, out string project, out string[] chips, out (string, string)[] programs)) continue;
					string stamp = BundledProjectInstaller.Stamp(project, chips, programs);
					string had = BundledProjectInstaller.InstalledStamp(installed, name);
					if (had == stamp) continue;

					if (had == null) BundledProjectInstaller.Install(name, project, chips, programs);
					else
					{
						string kept = BundledProjectInstaller.Update(name, project, chips, programs, Language.IsPolish ? "stary" : "old");
						if (kept != null) Debug.Log($"Example '{name}' updated; the changed copy is now '{kept}'.");
					}

					installed.RemoveAll(entry => entry == name || entry.StartsWith(name + "@", StringComparison.Ordinal));
					installed.Add(BundledProjectInstaller.Entry(name, stamp));
					changed = true;
				}
				catch (Exception e)
				{
					Debug.LogWarning($"Could not install the example project '{name}': {e.Message}");
				}
			}

			if (!changed) return;
			AppSettings settings = ActiveAppSettings;
			settings.InstalledBundledProjects = installed.ToArray();
			SaveAppSettings(settings);
		}

		static bool ReadBundledProject(string name, out string project, out string[] chips, out (string, string)[] programs)
		{
			string folder = $"{BundledProjectInstaller.ResourcesFolder}/{name}";
			TextAsset projectAsset = Resources.Load<TextAsset>($"{folder}/ProjectDescription");
			project = projectAsset?.text;
			chips = Resources.LoadAll<TextAsset>($"{folder}/Chips").Select(c => c.text).ToArray();
			// Unity drops the extension of a text asset; the programs are all .txt files
			programs = Resources.LoadAll<TextAsset>($"{folder}/Programs").Select(p => (p.name + ".txt", p.text)).ToArray();
			return project != null;
		}

		// Copies one example project into the projects folder, unless a project of that name is
		// there already (the start screen also uses this to bring back a deleted example).
		// Returns false if the example could not be read.
		public static bool InstallBundledProject(string name)
		{
			try
			{
				if (!ReadBundledProject(name, out string project, out string[] chips, out (string, string)[] programs)) return false;
				BundledProjectInstaller.Install(name, project, chips, programs);
				return true;
			}
			catch (Exception e)
			{
				Debug.LogWarning($"Could not install the example project '{name}': {e.Message}");
				return false;
			}
		}

		// Saves settings that do not change the window (unlike SaveAndApplyAppSettings).
		public static void SaveAppSettings(AppSettings settings)
		{
			ActiveAppSettings = AppSettings.Normalize(settings);
			Simulation.GpuSimulator.SelectedDevice = ActiveAppSettings.GpuSimulationDevice;
			Simulation.GpuSimulator.Mode = ActiveAppSettings.GpuSimulationMode == (int)Simulation.GpuMode.EveryGate ? Simulation.GpuMode.EveryGate : Simulation.GpuMode.Auto;
			Language.Set((Language.Choice)ActiveAppSettings.Language);
			Saver.SaveAppSettings(ActiveAppSettings);
		}

		public static void Update()
		{
			if (UIDrawer.ActiveMenu != UIDrawer.MenuType.MainMenu)
			{
				CameraController.Update();
				ActiveProject.Update();

				InteractionState.ClearFrame();
				WorldDrawer.DrawWorld(ActiveProject);
			}

			UIDrawer.Draw();

			Cloud.Update();
			AppUpdater.Update();
			SpeedTest.UpdateCommandLine();
			HandleGlobalInput();
		}


		public static void SaveAndApplyAppSettings(AppSettings newSettings)
		{
			newSettings = AppSettings.Normalize(newSettings);
			// Save new settings
			ActiveAppSettings = newSettings;
			Simulation.GpuSimulator.SelectedDevice = newSettings.GpuSimulationDevice;
			Simulation.GpuSimulator.Mode = newSettings.GpuSimulationMode == (int)Simulation.GpuMode.EveryGate ? Simulation.GpuMode.EveryGate : Simulation.GpuMode.Auto;
			Language.Set((Language.Choice)newSettings.Language);
			Saver.SaveAppSettings(newSettings);
			// Apply settings to app. Window size and mode are desktop settings: on a phone
			// SetResolution fixes the drawing surface to the size the screen had at start-up, so
			// the picture no longer follows the screen when the phone turns.
			if (!Application.isMobilePlatform)
			{
				(int width, int height) = newSettings.fullscreenMode is FullScreenMode.Windowed
					? AppSettings.WindowSizeThatFits(newSettings.ResolutionX, newSettings.ResolutionY, FullScreenResolution.x, FullScreenResolution.y)
					: (FullScreenResolution.x, FullScreenResolution.y);
				Screen.SetResolution(width, height, newSettings.fullscreenMode);
			}

			QualitySettings.vSyncCount = newSettings.VSyncEnabled ? 1 : 0;
		}

		static bool quitConfirmed;

		// Called by Unity before the game closes, however it is closed; false keeps it open. Asks
		// first when the open chip has changes that are not saved. Phones do not wait for an answer.
		public static bool WantsToQuit()
		{
			if (quitConfirmed || Application.isMobilePlatform || UIDrawer.ActiveMenu == UIDrawer.MenuType.MainMenu) return true;

			try
			{
				if (Project.ActiveProject == null) return true;
				if (!Project.ActiveProject.ActiveChipHasUnsavedChanges())
				{
					Autosave.Clear();
					return true;
				}
			}
			catch (Exception e)
			{
				Debug.LogWarning("Could not check for unsaved changes: " + e.Message);
				return true;
			}

			UnsavedChangesPopup.OpenBeforeQuit();
			return false;
		}

		public static void QuitWithoutAsking()
		{
			quitConfirmed = true;
			Autosave.Clear();
			Application.Quit();
		}

		public static void LoadMainMenu()
		{
			UIDrawer.SetActiveMenu(UIDrawer.MenuType.MainMenu);
		}

		public static void CreateOrLoadProject(string projectName, string startupChipName = "")
		{
			SpeedTest.Stop();
			Autosave.OnProjectClosed();
			CameraController.ForgetAllViews();
			if (Loader.ProjectExists(projectName)) ActiveProject = LoadProject(projectName);
			else ActiveProject = CreateProject(projectName);
			ApplySharedClockSpeed(ActiveProject);

			if (string.IsNullOrEmpty(startupChipName)) startupChipName = ActiveProject.description.StartupChipName ?? string.Empty;
			ActiveProject.LoadDevChipOrCreateNewIfDoesntExist(startupChipName);
			ActiveProject.StartSimulation();
			ActiveProject.audioState = audioState;
			UIDrawer.SetActiveMenu(UIDrawer.MenuType.None);
			NoticePopup.OnProjectOpened(ActiveProject, Autosave.OnProjectOpened(ActiveProject));
		}

		// Runs the project at the clock speed set for all projects, unless it has its own.
		static void ApplySharedClockSpeed(Project project)
		{
			ProjectDescription before = project.description;
			ProjectDescription after = SimulationSpeed.ApplyShared(before, ActiveAppSettings);
			project.description = after;
			if (before.Prefs_SimOwnClockSpeed != after.Prefs_SimOwnClockSpeed || before.Prefs_SimTargetStepsPerSecond != after.Prefs_SimTargetStepsPerSecond)
			{
				project.SaveCurrentProjectDescription();
			}
		}

		static Project CreateProject(string projectName)
		{
			ProjectDescription initialDescription = new()
			{
				ProjectName = projectName,
				DLSVersion_LastSaved = DLSVersion.ToString(),
				DLSVersion_EarliestCompatible = DLSVersion_EarliestCompatible.ToString(),
				CreationTime = DateTime.Now,
				Prefs_ChipPinNamesDisplayMode = PreferencesMenu.DisplayMode_OnHover,
				Prefs_MainPinNamesDisplayMode = PreferencesMenu.DisplayMode_OnHover,
				// New projects start with the grid shown and parts snapping to it.
				Prefs_GridDisplayMode = 1,
				Prefs_Snapping = PreferencesMenu.Snapping_IfGridShown,
				Prefs_SimStepsPerClockTick = 250,
				Prefs_SimTargetStepsPerSecond = SimulationSpeed.SharedTarget(ActiveAppSettings, 250),
				Prefs_SimOwnClockSpeed = false,
				Prefs_SimPaused = false,
				AllCustomChipNames = Array.Empty<string>(),
				StarredList = BuiltinCollectionCreator.GetDefaultStarredList().ToList(),
				ChipCollections = new List<ChipCollection>(BuiltinCollectionCreator.CreateDefaultChipCollections())
			};

			Saver.SaveProjectDescription(initialDescription);
			return LoadProject(projectName);
		}

		// A folder in the system's file browser. The path is turned into a proper file:// address,
		// so spaces and letters such as ł in the user's name (C:/Users/Bartłomiej K/...) survive.
		public static void OpenFolder(string path) => Application.OpenURL(new Uri(Path.GetFullPath(path)).AbsoluteUri);

		public static void OpenSaveDataFolderInFileBrowser()
		{
			try
			{
				string path = SavePaths.AllData;

				if (!Directory.Exists(path)) throw new Exception("Path does not not exist: " + path);

				OpenFolder(path);
			}
			catch (Exception e)
			{
				Debug.LogError("Error opening folder: " + e.Message);
			}
		}

		static Project LoadProject(string projectName) => Loader.LoadProject(projectName);

		static void HandleGlobalInput()
		{
			if (KeyboardShortcuts.OpenSaveDataFolderShortcutTriggered) OpenSaveDataFolderInFileBrowser();
		}

		public class Version
		{
			public readonly int Major;
			public readonly int Minor;
			public readonly int Patch;

			public Version(int major, int minor, int patch)
			{
				Major = major;
				Minor = minor;
				Patch = patch;
			}

			public int ToInt() => Major * 100000 + Minor * 1000 + Patch;

			public static Version Parse(string versionString)
			{
				string[] versionParts = versionString.Split('.');
				int major = int.Parse(versionParts[0]);
				int minor = int.Parse(versionParts[1]);
				int patch = int.Parse(versionParts[2]);
				return new Version(major, minor, patch);
			}

			public static bool TryParse(string versionString, out Version version)
			{
				try
				{
					version = Parse(versionString);
					return true;
				}
				catch
				{
					version = null;
					return false;
				}
			}

			public override string ToString() => $"{Major}.{Minor}.{Patch}";
		}
	}
}