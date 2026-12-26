using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using DLS.Description;
using DLS.Game;
using DLS.Game.Updates;
using DLS.SaveSystem;
using DLS.Simulation;
using Seb.Helpers;
using Seb.Types;
using Seb.Vis;
using Seb.Vis.UI;
using UnityEngine;

namespace DLS.Graphics
{
	public static class MainMenu
	{
		public const int MaxProjectNameLength = 20;

		static MenuScreen activeMenuScreen = MenuScreen.Main;
		static PopupKind activePopup = PopupKind.None;
		static AppSettings EditedAppSettings;

		static readonly UIHandle ID_ProjectNameInput = new("MainMenu_ProjectNameInputField");
		static readonly UIHandle ID_DisplayResolutionWheel = new("MainMenu_DisplayResolutionWheel");
		static readonly UIHandle ID_FullscreenWheel = new("MainMenu_FullscreenWheel");
		static readonly UIHandle ID_ProjectsScrollView = new("MainMenu_ProjectsScrollView");
		static readonly UIHandle ID_KeyBindingsScrollView = new("MainMenu_KeyBindingsScrollView");

		static readonly string[] SettingsWheelFullScreenOptions = { "OFF", "MAXIMIZED", "BORDERLESS", "EXCLUSIVE" };
		static readonly FullScreenMode[] FullScreenModes = { FullScreenMode.Windowed, FullScreenMode.MaximizedWindow, FullScreenMode.FullScreenWindow, FullScreenMode.ExclusiveFullScreen };
		static readonly string[] SettingsWheelVSyncOptions = { "OFF", "ON" };
		static readonly string[] SettingsWheelTextOptions = { "NORMAL", "LARGE" };
		static Task<string[]> simulationDevices;
		static readonly string[] SettingsWheelRenderingOptions = { "STANDARD", "GPU (BETA)" };
		static readonly string[] SettingsWheelBackupIntervalOptions = AppSettings.BackupIntervalMinutesOptions.Select(minutes => minutes + " minutes").ToArray();

		static readonly Func<string, bool> projectNameValidator = ProjectNameValidator;
		static readonly UI.ScrollViewDrawContentFunc projectListDrawer = DrawProjectList;
		static readonly UI.ScrollViewDrawContentFunc keyBindingsScrollViewDrawer = DrawKeyBindingsScrollView;
		static readonly ShortcutAction[] configurableShortcutActions = (ShortcutAction[])Enum.GetValues(typeof(ShortcutAction));
		static int shortcutCaptureIndex = -1;

		static readonly Vector2Int[] Resolutions =
		{
			new(960, 540),
			new(1280, 720),
			new(1920, 1080),
			new(2560, 1440)
		};

		static readonly string[] ResolutionNames = Resolutions.Select(r => ResolutionToString(r)).ToArray();
		static ProjectDescription[] allProjectDescriptions;
		static string[] allProjectNames;
		static (bool compatible, string message)[] projectCompatibilities;
		static string[] projectWarnings;
		static string projectThatFailedToOpen;
		static string[] projectSummaries;
		// Indices of the projects, most recently used first.
		static int[] projectOrder;
		// The settings as they were when their screen opened, to tell whether anything was changed.
		static AppSettings? settingsWhenOpened;

		static int selectedProjectIndex;
		static ProjectBackupInfo[] backupList = Array.Empty<ProjectBackupInfo>();
		static int backupRestoreIndex = -1;
		static string backupError = string.Empty;

		static readonly string versionString = $"v{Main.SandwiredVersion}  \u2022  {Main.SandwiredLastUpdatedString}";
		static string SelectedProjectName => allProjectDescriptions[selectedProjectIndex].ProjectName;

		public static void Draw()
		{
			SandwiredEngine.UpdatePaused();

			if (KeyboardShortcuts.CancelShortcutTriggered && activePopup == PopupKind.None)
			{
				if (activeMenuScreen == MenuScreen.KeyBindings && shortcutCaptureIndex >= 0)
				{
					shortcutCaptureIndex = -1;
				}
				else if (activeMenuScreen != MenuScreen.Cloud || !CloudScreens.GoBack())
				{
					BackToMain();
				}
			}

			if (ProjectsChanged && activePopup == PopupKind.None) RefreshLoadedProjects();
			UI.DrawFullscreenPanel(SandwiredUI.Screen);

			using (UI.BeginDisabledScope(activePopup != PopupKind.None))
			{
				DrawSidebar();

				switch (activeMenuScreen)
				{
					case MenuScreen.Main:
						DrawProjectsScreen();
						break;
					case MenuScreen.Settings:
						DrawSettingsScreen();
						break;
					case MenuScreen.KeyBindings:
						DrawKeyBindingsScreen();
						break;
					case MenuScreen.About:
						DrawAboutScreen();
						break;
					case MenuScreen.Cloud:
						DrawCloudScreen();
						break;
				}
			}

			switch (activePopup)
			{
				case PopupKind.DeleteConfirmation:
					DrawDeleteProjectConfirmationPopup();
					break;
				case PopupKind.Backups:
					DrawBackupsPopup();
					break;
				case PopupKind.NamePopup_RenameProject:
					DrawNamePopup();
					break;
				case PopupKind.NamePopup_DuplicateProject:
					DrawNamePopup();
					break;
				case PopupKind.NamePopup_NewProject:
					DrawNamePopup();
					break;
			}
		}

		// The cloud saved or changed projects here; the list is read again when it can be.
		public static bool ProjectsChanged;

		// The player is naming or deleting a project, on the desktop or on a phone.
		public static bool IsPopupOpen => UIDrawer.ActiveMenu == UIDrawer.MenuType.MainMenu && (MobileUI.IsActive ? MobileMainMenu.IsEditingProject : activePopup != PopupKind.None);

		public static void ShowCloud() => activeMenuScreen = MenuScreen.Cloud;

		static void DrawCloudScreen()
		{
			DrawScreenTitle(CloudScreens.Title, CloudScreens.Subtitle);
			Vector2 backSize = new(11, 2.9f);
			if (CloudScreens.CanGoBack && DesktopTheme.IconButton("BACK", MobileIcon.Back, DesktopTheme.Neutral, new Vector2(ContentLeft + ContentWidth - backSize.x, ContentTop), backSize)) CloudScreens.GoBack();
			const float bottom = 1.5f;
			CloudScreens.Draw(new Rect(ContentLeft, bottom, ContentWidth, ContentTop - 5.2f - bottom), false);
		}

		public static void OnMenuOpened()
		{
			activeMenuScreen = MenuScreen.Main;
			activePopup = PopupKind.None;
			selectedProjectIndex = -1;
			backupRestoreIndex = -1;
			backupError = string.Empty;
			RefreshLoadedProjects();
		}

		// ---- Sidebar: the logo, the screens, the version and updates ----

		const float SidebarWidth = 19;
		const float ContentLeft = SidebarWidth + 4;
		const float ContentWidth = UI.DefaultWidth - ContentLeft - 4;
		static float ContentTop => UI.Height - 4;

		static void DrawSidebar()
		{
			UI.DrawPanel(UI.TopLeft, new Vector2(SidebarWidth, UI.Height), MobileTheme.BarCol, Anchor.TopLeft);
			UI.DrawLine(new Vector2(SidebarWidth, 0), new Vector2(SidebarWidth, UI.Height), 0.06f, MobileTheme.LineCol);

			// The logo's square has room round the chip for its pins, so it is placed by the chip.
			const float logoSize = 6.2f;
			Vector2 logoCentre = new(1.6f + logoSize * SandwiredLogo.DrawnFraction / 2, UI.Height - 5f);
			SandwiredLogo.Draw(logoCentre, logoSize);
			Vector2 titlePos = new(logoCentre.x + logoSize * SandwiredLogo.DrawnFraction / 2 + 1.1f, logoCentre.y + 0.5f);
			// The title is shrunk if needed to stay inside the sidebar.
			float titleWidth = UI.CalculateTextSize("SANDWIRED", 3.6f, FontType.Born2bSporty).x;
			float titleSize = Mathf.Min(3.6f, 3.6f * (SidebarWidth - 0.8f - titlePos.x) / titleWidth);
			UI.DrawText("SANDWIRED", FontType.Born2bSporty, titleSize, titlePos, Anchor.TextCentreLeft, Color.white);
			DesktopTheme.Text("logic simulator", titlePos + Vector2.down * 2.15f, 0.42f, SandwiredUI.DimText);

			float y = UI.Height - 11;
			if (SidebarItem("PROJECTS", activeMenuScreen == MenuScreen.Main, ref y)) BackToMain();
			bool cloud = activeMenuScreen == MenuScreen.Cloud;
			if (SidebarItem("GALLERY", cloud && CloudScreens.InGallery, ref y))
			{
				CloudScreens.OpenGallery();
				ShowCloud();
			}

			if (SidebarItem("CLOUD", cloud && CloudScreens.InAccount, ref y))
			{
				CloudScreens.OpenAccount();
				ShowCloud();
			}

			if (SidebarItem("SETTINGS", activeMenuScreen == MenuScreen.Settings, ref y)) OpenSettings();
			if (SidebarItem("SHORTCUTS", activeMenuScreen == MenuScreen.KeyBindings, ref y)) OpenKeyBindings();
			if (SidebarItem("ABOUT", activeMenuScreen == MenuScreen.About, ref y)) activeMenuScreen = MenuScreen.About;

			y = 9.6f;
			DrawUpdateStatus(ref y);
			y = 5.2f;
			if (SidebarItem("QUIT", false, ref y)) Quit();
			DesktopTheme.Text(versionString, new Vector2(1.6f, 1.2f), 0.42f, SandwiredUI.DimText);

			if (activePopup != PopupKind.None) return;
			if (KeyboardShortcuts.MainMenu_NewProjectShortcutTriggered) StartNewProject();
			else if (KeyboardShortcuts.MainMenu_OpenProjectShortcutTriggered) BackToMain();
			else if (KeyboardShortcuts.MainMenu_SettingsShortcutTriggered && activeMenuScreen != MenuScreen.Settings) OpenSettings();
			else if (KeyboardShortcuts.MainMenu_QuitShortcutTriggered) Quit();
		}

		static bool SidebarItem(string label, bool current, ref float y)
		{
			const float height = 2.9f;
			ButtonTheme theme = DesktopTheme.Quiet;
			theme.buttonCols.normal = current ? MobileTheme.CardCol : MobileTheme.BarCol;
			theme.textCols.normal = current ? Color.white : SandwiredUI.SecondaryText;
			Vector2 topLeft = new(0.8f, y);
			bool pressed = UI.Button(label, theme, topLeft, new Vector2(SidebarWidth - 1.6f, height), true, false, false, Anchor.TopLeft, true, 1.2f);
			if (current) UI.DrawRoundedPanel(topLeft + new Vector2(0, -0.6f), new Vector2(0.26f, height - 1.2f), SandwiredUI.Gold, Anchor.TopLeft, 0.13f);
			y -= height + 0.35f;
			return pressed;
		}

		// A button while there is something to press, with a line on what the updater is doing.
		static void DrawUpdateStatus(ref float y)
		{
			if (!AppUpdater.Supported) return;
			string label = AppUpdater.ActionLabel;
			string status = AppUpdater.StatusText;
			bool available = AppUpdater.Current == AppUpdater.State.Available;

			if (label != null)
			{
				Vector2 size = new(SidebarWidth - 1.6f, 2.4f);
				ButtonTheme theme = MobileTheme.WithFontScale(available ? DesktopTheme.Primary : DesktopTheme.Quiet, 0.85f);
				if (UI.Button(label, theme, new Vector2(0.8f, y), size, true, false, false, Anchor.TopLeft)) AppUpdater.RunAction();
			}

			if (string.IsNullOrEmpty(status)) return;
			float lineY = y + 1f;
			List<string> lines = DesktopTheme.Wrap(status, SidebarWidth - 3.2f, 0.42f);
			for (int i = lines.Count - 1; i >= 0; i--, lineY += 1.3f)
			{
				DesktopTheme.Text(lines[i], new Vector2(1.6f, lineY), 0.42f, available ? SandwiredUI.Gold : SandwiredUI.DimText);
			}
		}

		// The name of the open screen, at the top of the content.
		static void DrawScreenTitle(string title, string subtitle)
		{
			DesktopTheme.Text(title, new Vector2(ContentLeft, ContentTop - 0.9f), 1.25f, Color.white, Anchor.TextCentreLeft, true);
			DesktopTheme.Text(subtitle, new Vector2(ContentLeft, ContentTop - 3.2f), 0.52f, SandwiredUI.DimText);
		}

		static void StartNewProject()
		{
			RefreshLoadedProjects();
			activeMenuScreen = MenuScreen.Main;
			activePopup = PopupKind.NamePopup_NewProject;
		}

		static void OpenSettings()
		{
			BeginEditingSettings();
			activeMenuScreen = MenuScreen.Settings;
		}

		public static void BeginEditingSettings()
		{
			EditedAppSettings = Main.ActiveAppSettings;
			settingsWhenOpened = null;
			shortcutCaptureIndex = -1;
			OnSettingsMenuOpened();
		}

		public static bool IsCapturingShortcut => shortcutCaptureIndex >= 0;
		public static void CancelShortcutCapture() => shortcutCaptureIndex = -1;

		static void OpenKeyBindings()
		{
			EditedAppSettings = Main.ActiveAppSettings;
			shortcutCaptureIndex = -1;
			activeMenuScreen = MenuScreen.KeyBindings;
		}

		// The examples that come with Sandwired, with a line on what each one is.
		static readonly (string name, string about)[] examples =
		{
			("Basics", "from NAND gates to adders, flip-flops and counters"),
			("Clock", "a digital clock with six digits, ticking every second"),
			("Computer", "an 8-bit computer built from NAND gates, playing Snake (W A S D)"),
			("Z80", "a Z80 processor built from NAND gates, running real machine code")
		};

		// ---- Projects ----

		public static ScrollViewTheme CardScrollTheme
		{
			get
			{
				ScrollViewTheme theme = DrawSettings.ActiveUITheme.ScrollTheme;
				theme.backgroundCol = SandwiredUI.Screen;
				theme.scrollBarColBackground = SandwiredUI.Screen;
				theme.scrollBarColNormal = MobileTheme.LineCol;
				theme.scrollBarColHover = DrawSettings.ActiveUITheme.ScrollTheme.scrollBarColNormal;
				theme.scrollBarColInactive = SandwiredUI.Screen;
				theme.scrollBarWidth = 0.6f;
				theme.padding = 0;
				return theme;
			}
		}

		static void DrawProjectsScreen()
		{
			if (allProjectDescriptions == null) RefreshLoadedProjects();
			DrawScreenTitle("PROJECTS", "Click a project to open it.");

			Vector2 newSize = new(15, 2.9f);
			Vector2 newPos = new(ContentLeft + ContentWidth - newSize.x, ContentTop);
			if (DesktopTheme.IconButton("NEW PROJECT", MobileIcon.Plus, DesktopTheme.Primary, newPos, newSize)) StartNewProject();

			const float listTop = 5.2f;
			Vector2 size = new(ContentWidth + 1.6f, ContentTop - listTop - 1.5f);
			UI.DrawScrollView(ID_ProjectsScrollView, new Vector2(ContentLeft, ContentTop - listTop), size, Anchor.TopLeft, CardScrollTheme, projectListDrawer);
		}

		// A list rather than pictures: projects are told apart by name and by when they were last
		// used. The user's own come first, most recently used at the top, then the examples.
		static void DrawProjectList(Vector2 topLeft, float width, bool isLayoutPass)
		{
			const float headingHeight = 2.4f;
			const float gap = 0.35f;
			width -= 1;

			Heading("YOUR PROJECTS");
			bool any = false;
			foreach (int i in projectOrder)
			{
				if (IsExample(allProjectNames[i])) continue;
				any = true;
				if (Project(i, projectSummaries[i])) return;
			}

			if (!any)
			{
				DesktopTheme.Text("None yet. Start one with New project, or look into an example.", topLeft + new Vector2(1.2f, -1.4f), 0.56f, SandwiredUI.DimText);
				UI.OverridePreviousBounds(Bounds2D.CreateFromTopLeftAndSize(topLeft, new Vector2(width, 2.6f)));
				topLeft.y -= 2.6f;
			}

			topLeft.y -= 1;
			Heading("EXAMPLES");
			foreach ((string name, string about) in examples)
			{
				int i = Array.IndexOf(allProjectNames, name);
				if (i >= 0)
				{
					if (Project(i, about)) return;
					continue;
				}

				// Deleted: clicking it brings it back.
				bool pressed = DrawRow(topLeft, width, name, about, false, true, false);
				topLeft.y -= ProjectRowHeight + gap;
				if (!pressed || isLayoutPass) continue;
				OpenExample(name);
				return;
			}

			void Heading(string text)
			{
				DesktopTheme.Text(text, topLeft + new Vector2(0.2f, -headingHeight / 2), 0.5f, SandwiredUI.Gold, Anchor.TextCentreLeft, true);
				UI.OverridePreviousBounds(Bounds2D.CreateFromTopLeftAndSize(topLeft, new Vector2(width, headingHeight)));
				topLeft.y -= headingHeight;
			}

			bool Project(int i, string about)
			{
				bool opened = DrawProjectRow(i, about, topLeft, width, isLayoutPass);
				topLeft.y -= ProjectRowHeight + gap;
				return opened;
			}
		}

		public static bool IsExample(string projectName) => Array.Exists(examples, example => example.name == projectName);

		static readonly (string label, PopupKind popup)[] projectActions =
		{
			("BACKUPS", PopupKind.Backups),
			("RENAME", PopupKind.NamePopup_RenameProject),
			("COPY", PopupKind.NamePopup_DuplicateProject),
			("DELETE", PopupKind.DeleteConfirmation)
		};

		// The examples are everyone's already; the player's own projects can be shared.
		const string ShareLabel = "SHARE";
		static readonly (string label, PopupKind popup)[] ownProjectActions = projectActions.Prepend((ShareLabel, PopupKind.None)).ToArray();

		const float ProjectRowHeight = 4.3f;
		const float ProjectRowPad = 1.2f;

		// Returns true once the project is being opened.
		static bool DrawProjectRow(int i, string about, Vector2 topLeft, float width, bool isLayoutPass)
		{
			bool compatible = projectCompatibilities[i].compatible;
			string warning = compatible ? projectWarnings[i] : projectCompatibilities[i].message;
			if (allProjectNames[i] == projectThatFailedToOpen) warning = "This project could not be opened.";
			bool hasWarning = !string.IsNullOrEmpty(warning);

			const float gap = 0.4f;
			Vector2 buttonSize = new(7.4f, 2.1f);
			(string label, PopupKind popup)[] rowActions = IsExample(allProjectNames[i]) ? projectActions : ownProjectActions;
			float actionsWidth = rowActions.Length * (buttonSize.x + gap) - gap;
			Bounds2D row = Bounds2D.CreateFromTopLeftAndSize(topLeft, new Vector2(width, ProjectRowHeight));
			Bounds2D actions = new(new Vector2(row.Right - ProjectRowPad - actionsWidth, row.Bottom), row.TopRight);
			bool overActions = !isLayoutPass && UI.MouseInsideBounds(actions);
			bool pressed = DrawRow(topLeft, width - actionsWidth, allProjectNames[i], hasWarning ? warning : about, hasWarning, compatible, overActions, width);

			ButtonTheme theme = MobileTheme.WithFontScale(DesktopTheme.Neutral, 0.9f);
			for (int b = 0; b < rowActions.Length; b++)
			{
				(string label, PopupKind popup) = rowActions[b];
				Vector2 pos = new(actions.Left + b * (buttonSize.x + gap), row.Centre.y);
				if (UI.Button(label, theme, pos, buttonSize, compatible || popup is PopupKind.DeleteConfirmation or PopupKind.Backups, false, false, Anchor.CentreLeft))
				{
					if (label == ShareLabel)
					{
						CloudScreens.OpenShare(allProjectNames[i]);
						ShowCloud();
						continue;
					}

					selectedProjectIndex = i;
					activePopup = popup;
					if (popup == PopupKind.Backups)
					{
						backupList = ProjectBackups.List(allProjectNames[i]);
						backupRestoreIndex = -1;
						backupError = string.Empty;
					}
					else if (popup is PopupKind.NamePopup_RenameProject or PopupKind.NamePopup_DuplicateProject) StartFromName(allProjectNames[i], popup);
				}
			}

			UI.OverridePreviousBounds(row);
			if (!pressed) return false;
			return TryOpenProject(allProjectNames[i]);
		}

		// A row of the list: a name and a line about it. Returns whether it was clicked.
		static bool DrawRow(Vector2 topLeft, float textWidth, string name, string about, bool warn, bool enabled, bool ignoreInputs, float rowWidth = 0)
		{
			ButtonTheme theme = DesktopTheme.Quiet;
			theme.buttonCols = new ButtonTheme.StateCols(MobileTheme.PanelCol, MobileTheme.CardCol, MobileTheme.CardCol, MobileTheme.PanelCol);
			Vector2 size = new(Mathf.Max(textWidth, rowWidth), ProjectRowHeight);
			bool pressed = UI.Button(string.Empty, theme, topLeft, size, enabled, false, false, Anchor.TopLeft, false, 0, ignoreInputs);
			Bounds2D row = UI.PrevBounds;

			float left = row.Left + ProjectRowPad;
			textWidth -= ProjectRowPad * 2 + 1;
			DesktopTheme.Text(DesktopTheme.Fit(name, textWidth, 0.78f, true), new Vector2(left, row.Centre.y + 0.75f), 0.78f, enabled ? Color.white : SandwiredUI.DimText, Anchor.TextCentreLeft, true);
			DesktopTheme.Text(DesktopTheme.Fit(about, textWidth, 0.5f), new Vector2(left, row.Centre.y - 0.95f), 0.5f, warn ? SandwiredUI.Gold : SandwiredUI.DimText);
			UI.OverridePreviousBounds(row);
			return pressed;
		}

		// A name that is free and not too long, so the copy can be made without typing one.
		public static string NameForDuplicate(string projectName) => ProjectBundle.FreeName(projectName, Language.IsPolish ? "kopia" : "copy");

		// The name field starts with the project's own name, selected so that typing replaces it.
		static void StartFromName(string projectName, PopupKind popup)
		{
			string name = popup == PopupKind.NamePopup_DuplicateProject ? NameForDuplicate(projectName) : projectName;
			InputFieldState field = UI.GetInputFieldState(ID_ProjectNameInput);
			field.SetText(name);
			field.SelectAll();
		}

		static DateTime LastUsed(ProjectDescription desc) => desc.LastSaveTime > desc.CreationTime ? desc.LastSaveTime : desc.CreationTime;

		// Opens an example; one that was deleted is copied back first.
		static void OpenExample(string name)
		{
			if (!Loader.ProjectExists(name) && !Main.InstallBundledProject(name)) return;
			TryOpenProject(name);
		}

		// A project that can't be opened (e.g. a damaged file) stays in the list and says so.
		static bool TryOpenProject(string name)
		{
			try
			{
				Main.CreateOrLoadProject(name);
				projectThatFailedToOpen = null;
				return true;
			}
			catch (Exception e)
			{
				Debug.LogException(e);
				UIDrawer.SetActiveMenu(UIDrawer.MenuType.MainMenu);
				projectThatFailedToOpen = name;
				ProjectsChanged = true;
				return false;
			}
		}

		static bool ProjectNameValidator(string inputString) => inputString.Length <= 20 && !SaveUtils.NameContainsForbiddenChar(inputString);

		static void RefreshLoadedProjects()
		{
			ProjectsChanged = false;
			allProjectDescriptions = Loader.LoadAllProjectDescriptions();
			allProjectNames = allProjectDescriptions.Select(d => d.ProjectName).ToArray();
			projectCompatibilities = allProjectDescriptions.Select(d => CanOpenProject(d)).ToArray();
			projectWarnings = allProjectDescriptions.Select(d => Loader.BuiltinNameConflictMessage(Loader.FindBuiltinNameConflicts(d))).ToArray();
			projectSummaries = allProjectDescriptions.Select(Summary).ToArray();
			projectOrder = Enumerable.Range(0, allProjectDescriptions.Length).OrderByDescending(i => LastUsed(allProjectDescriptions[i])).ToArray();
		}

		public static string Summary(ProjectDescription project) => ProjectSummary.Describe(project, DateTime.Now) + (Cloud.IsSaved(project.ProjectName) ? "  \u2022  in the cloud" : string.Empty);

		static (bool canOpen, string failureReason) CanOpenProject(ProjectDescription projectDescription)
		{
			try
			{
				Main.Version earliestCompatible = Main.Version.Parse(projectDescription.DLSVersion_EarliestCompatible);
				Main.Version currentVersion = Main.DLSVersion;

				// In case project was made with a newer version of the sim, check if this version is able to open it
				bool canOpen = currentVersion.ToInt() >= earliestCompatible.ToInt();
				string failureReason = canOpen ? string.Empty : $"This project requires version {earliestCompatible} or later.";
				return (canOpen, failureReason);
			}
			catch
			{
				Debug.Log("Incompatible project: " + projectDescription.ProjectName);
				return (false, "Unrecognized project format");
			}
		}

		static void BackToMain()
		{
			UI.GetInputFieldState(ID_ProjectNameInput).ClearText();
			activeMenuScreen = MenuScreen.Main;
			activePopup = PopupKind.None;
			backupRestoreIndex = -1;
			backupError = string.Empty;
			RefreshLoadedProjects();
		}

		// The wheel lists the processor, then the graphics cards that can simulate, each for every circuit
		// or only where that is faster (GpuMode).
		static void DrawSimulationSetting(WheelSelectorTheme wheel, string[] devices, Vector2 pos, Vector2 size)
		{
			string[] options = new string[devices.Length * 2 + 1];
			options[0] = "CPU";
			for (int i = 0; i < devices.Length; i++)
			{
				string name = ShortDeviceName(devices[i]);
				options[i * 2 + 1] = "AUTO: " + name;
				options[i * 2 + 2] = "GPU: " + name;
			}

			int device = Array.IndexOf(devices, EditedAppSettings.GpuSimulationDevice);
			int current = device < 0 ? 0 : device * 2 + (EditedAppSettings.GpuSimulationMode == (int)GpuMode.EveryGate ? 2 : 1);
			int chosen = UI.WheelSelector(current, options, pos, size, wheel, Anchor.CentreRight, enabled: devices.Length > 0);
			// A chosen card that is missing right now stays chosen.
			if (chosen == current) return;
			EditedAppSettings.GpuSimulationDevice = chosen == 0 ? string.Empty : devices[(chosen - 1) / 2];
			EditedAppSettings.GpuSimulationMode = (int)(chosen % 2 == 0 ? GpuMode.EveryGate : GpuMode.Auto);
		}

		// Why no graphics card can simulate, in words for the player: the driver's own message can
		// be long and technical (it is in the log).
		static string NoCardReason()
		{
			string reason = GpuSimulator.NoDeviceReason;
			return reason is "no graphics card with Vulkan" or "no Vulkan driver" or "not on this platform" ? reason : "Vulkan did not start";
		}

		static string ShortDeviceName(string name)
		{
			foreach (string noise in new[] { "(R)", "(TM)", "NVIDIA ", "AMD ", "Intel ", " Graphics" }) name = name.Replace(noise, "");
			name = name.Trim();
			return name.Length > 20 ? name.Substring(0, 20) : name;
		}

		static void OnSettingsMenuOpened()
		{
			// Looking for graphics cards loads their drivers, so it does not hold up the menu.
			simulationDevices ??= Task.Run(() => GpuSimulator.Devices);

			// Automatically select whichever resolution option is closest to current window size
			WheelSelectorState resolutionWheelState = UI.GetWheelSelectorState(ID_DisplayResolutionWheel);
			int closestMatchError = int.MaxValue;
			for (int i = 0; i < Resolutions.Length; i++)
			{
				int matchError = Mathf.Min(Mathf.Abs(Screen.width - Resolutions[i].x), Mathf.Abs(Screen.height - Resolutions[i].y));
				if (matchError < closestMatchError)
				{
					closestMatchError = matchError;
					resolutionWheelState.index = i;
				}
			}

			// Automatically set curr fullscreen mode
			WheelSelectorState fullscreenWheelState = UI.GetWheelSelectorState(ID_FullscreenWheel);
			for (int i = 0; i < FullScreenModes.Length; i++)
			{
				if (Screen.fullScreenMode == FullScreenModes[i])
				{
					fullscreenWheelState.index = i;
					break;
				}
			}
		}

		static void DrawSettingsScreen()
		{
			DrawScreenTitle("SETTINGS", "For all projects. A project's own settings are in its menu.");
			DrawSettingsBody(ContentLeft, ContentTop - 6);
		}

		public const float SettingsWidth = 66;

		// The settings for all projects, also shown inside a project.
		public static void DrawSettingsBody(float left, float y, float bottom = 0)
		{
			DrawSettings.UIThemeDLS theme = DrawSettings.ActiveUITheme;
			WheelSelectorTheme wheel = theme.OptionsWheel;
			wheel.buttonTheme.fontSize *= 0.78f;
			const float width = SettingsWidth;
			float right = left + width - 1.2f;
			Vector2 wheelSize = new(30, 2.4f);

			y = Section("WINDOW AND LANGUAGE", 6, y);
			Vector2 control = Row("Language", null);
			int languageOld = Language.IsPolish ? 1 : 0;
			int languageNew = UI.WheelSelector(languageOld, languageNames, control, wheelSize, wheel, Anchor.CentreRight);
			if (languageNew != languageOld) ChooseLanguage(languageNew == 1 ? Language.Choice.Polish : Language.Choice.English);

			bool resEnabled = EditedAppSettings.fullscreenMode == FullScreenMode.Windowed;
			control = Row("Resolution", resEnabled ? "The size of the window." : "Turn full screen off to choose.");
			int resIndex = UI.GetWheelSelectorState(ID_DisplayResolutionWheel).index;
			if (resEnabled) resIndex = UI.WheelSelector(ID_DisplayResolutionWheel, ResolutionNames, control, wheelSize, wheel, Anchor.CentreRight);
			else DesktopTheme.Text(ResolutionToString(Main.FullScreenResolution), control + Vector2.left * 0.4f, 0.66f, SandwiredUI.DimText, Anchor.TextCentreRight);
			EditedAppSettings.ResolutionX = Resolutions[resIndex].x;
			EditedAppSettings.ResolutionY = Resolutions[resIndex].y;

			control = Row("Full screen", null);
			EditedAppSettings.fullscreenMode = FullScreenModes[UI.WheelSelector(ID_FullscreenWheel, SettingsWheelFullScreenOptions, control, wheelSize, wheel, Anchor.CentreRight)];

			control = Row("VSync", "No tearing; the picture waits for the screen.");
			EditedAppSettings.VSyncEnabled = UI.WheelSelector(EditedAppSettings.VSyncEnabled ? 1 : 0, SettingsWheelVSyncOptions, control, wheelSize, wheel, Anchor.CentreRight) == 1;

			string[] devices = simulationDevices is { IsCompletedSuccessfully: true } ? simulationDevices.Result : Array.Empty<string>();
			control = Row("Text size", null);
			bool largeText = UI.WheelSelector(EditedAppSettings.LargeText ? 1 : 0, SettingsWheelTextOptions, control, wheelSize, wheel, Anchor.CentreRight) == 1;
			if (largeText != EditedAppSettings.LargeText) ChooseLargeText(largeText);

			control = Row("Hints", "Tips and tooltips in the editor. Closing a hint hides them all.");
			EditedAppSettings.DisableHints = UI.WheelSelector(EditedAppSettings.DisableHints ? 0 : 1, SettingsWheelVSyncOptions, control, wheelSize, wheel, Anchor.CentreRight) == 0;

			y = Section("PERFORMANCE AND UPDATES", devices.Length > 0 ? 4 : 3, y);
			// An experimental GPU cache; not available where shapes are drawn from meshes, e.g. the browser.
			bool gpuAvailable = Seb.Vis.Draw.SupportsCachedShapes; // the class: MainMenu has a Draw() method of its own
			control = Row("Rendering", "GPU: smoother with big circuits.");
			int renderingSetting = UI.WheelSelector(EditedAppSettings.GpuRendering && gpuAvailable ? 1 : 0, SettingsWheelRenderingOptions, control, wheelSize, wheel, Anchor.CentreRight, enabled: gpuAvailable);
			if (gpuAvailable) EditedAppSettings.GpuRendering = renderingSetting == 1;

			bool noCard = simulationDevices is { IsCompleted: true } && devices.Length == 0;
			control = Row("Simulation", noCard ? "Only on the processor here: " + NoCardReason() + "." : "On the processor or, experimentally, a graphics card.");
			DrawSimulationSetting(wheel, devices, control, wheelSize);

			if (devices.Length > 0)
			{
				control = Row("Speed test", string.IsNullOrEmpty(SpeedTest.Report) || bottom <= 0 ? "Compares the processor and the card on the examples." : "The results are in Settings on the start screen.");
				if (UI.Button(SpeedTest.Running ? "MEASURING..." : "CPU VS GPU", DesktopTheme.Neutral, control, wheelSize, !SpeedTest.Running, false, false, Anchor.CentreRight))
				{
					SpeedTest.Start(Array.IndexOf(devices, EditedAppSettings.GpuSimulationDevice) >= 0 ? EditedAppSettings.GpuSimulationDevice : devices[0]);
				}
			}

			control = Row("Check for new versions", "Looks for a newer version when Sandwired starts.");
			EditedAppSettings.DisableUpdateCheck = UI.WheelSelector(EditedAppSettings.DisableUpdateCheck ? 0 : 1, SettingsWheelVSyncOptions, control, wheelSize, wheel, Anchor.CentreRight) == 0;

			y = Section("BACKUPS", 2, y);
			control = Row("Automatic backups", "Up to 10 copies per project. Restore them in the project's BACKUPS.");
			EditedAppSettings.AutoBackupsDisabled = UI.WheelSelector(EditedAppSettings.AutoBackupsDisabled ? 0 : 1, SettingsWheelVSyncOptions, control, wheelSize, wheel, Anchor.CentreRight) == 0;

			int interval = AppSettings.IsValidBackupInterval(EditedAppSettings.BackupIntervalMinutes) ? EditedAppSettings.BackupIntervalMinutes : AppSettings.DefaultBackupIntervalMinutes;
			int intervalIndex = Array.IndexOf(AppSettings.BackupIntervalMinutesOptions, interval);
			control = Row("Every", "Copies are kept on this computer.");
			intervalIndex = UI.WheelSelector(intervalIndex, SettingsWheelBackupIntervalOptions, control, wheelSize, wheel, Anchor.CentreRight, enabled: !EditedAppSettings.AutoBackupsDisabled);
			if (!EditedAppSettings.AutoBackupsDisabled) EditedAppSettings.BackupIntervalMinutes = AppSettings.BackupIntervalMinutesOptions[intervalIndex];

			float resultsHeight = 2.3f + 2 * RowHeight + 0.6f;
			if (!string.IsNullOrEmpty(SpeedTest.Report) && y - resultsHeight > bottom)
			{
				string[] speedLines = SpeedTest.Report.Split('\n');
				float top = y;
				y = Section("SPEED TEST", 2, y);
				for (int i = 0; i < speedLines.Length; i++)
				{
					DesktopTheme.Text(speedLines[i].TrimEnd('\r'), new Vector2(left + 1.2f, top - 2.9f - i * 1.2f * DesktopTheme.RowZoom / 1.18f), 0.46f, SandwiredUI.SecondaryText);
				}
			}

			settingsWhenOpened ??= EditedAppSettings;
			if (SettingsChanged(EditedAppSettings, settingsWhenOpened.Value))
			{
				Vector2 buttonSize = new(11, 2.7f);
				Vector2 pos = new(left + width - buttonSize.x, y - 0.3f);
				if (UI.Button("APPLY", DesktopTheme.Primary, pos, buttonSize, true, false, false, Anchor.TopLeft))
				{
					Main.SaveAndApplyAppSettings(EditedAppSettings);
					settingsWhenOpened = EditedAppSettings;
				}

				pos.x -= buttonSize.x + 0.6f;
				if (UI.Button("DISCARD", DesktopTheme.Neutral, pos, buttonSize, true, false, false, Anchor.TopLeft)) OpenSettings();
			}

			// A card with room for a number of rows; returns where the next section starts.
			float Section(string title, int rows, float top)
			{
				const float titleHeight = 2.3f;
				float height = titleHeight + rows * RowHeight + 0.6f;
				UI.DrawRoundedPanel(new Vector2(left, top), new Vector2(width, height), MobileTheme.PanelCol, Anchor.TopLeft, 0.45f);
				DesktopTheme.Text(title, new Vector2(left + 1.2f, top - titleHeight / 2 - 0.1f), 0.5f, SandwiredUI.Gold, Anchor.TextCentreLeft, true);
				rowTop = top - titleHeight;
				return top - height - 0.9f;
			}

			// The next row of the section: its name and a line on what it does. Returns the right
			// edge for its control.
			Vector2 Row(string label, string about)
			{
				float centreY = rowTop - RowHeight / 2;
				bool hasAbout = !string.IsNullOrEmpty(about);
				DesktopTheme.Text(label, new Vector2(left + 1.2f, centreY + (hasAbout ? 0.62f * DesktopTheme.RowZoom / 1.18f : 0)), 0.74f, Color.white);
				if (hasAbout) DesktopTheme.Text(about, new Vector2(left + 1.2f, centreY - 0.75f * DesktopTheme.RowZoom / 1.18f), 0.48f, SandwiredUI.DimText);
				rowTop -= RowHeight;
				return new Vector2(right, centreY);
			}
		}

		static readonly string[] languageNames = { "English", "Polski" };

		// Takes effect at once, without APPLY.
		static void ChooseLanguage(Language.Choice choice)
		{
			EditedAppSettings.Language = (int)choice;
			AppSettings settings = Main.ActiveAppSettings;
			settings.Language = (int)choice;
			Main.SaveAppSettings(settings);
		}

		// Takes effect at once, like the language: nothing about the window changes.
		static void ChooseLargeText(bool large)
		{
			EditedAppSettings.LargeText = large;
			if (settingsWhenOpened.HasValue)
			{
				AppSettings opened = settingsWhenOpened.Value;
				opened.LargeText = large;
				settingsWhenOpened = opened;
			}

			AppSettings settings = Main.ActiveAppSettings;
			settings.LargeText = large;
			Main.SaveAppSettings(settings);
		}

		static float RowHeight => 3.2f * DesktopTheme.RowZoom / 1.18f;
		static float rowTop; // of the next row in the settings

		static bool SettingsChanged(AppSettings a, AppSettings b) =>
			a.ResolutionX != b.ResolutionX || a.ResolutionY != b.ResolutionY || a.fullscreenMode != b.fullscreenMode || a.VSyncEnabled != b.VSyncEnabled ||
			a.GpuRendering != b.GpuRendering || a.GpuSimulationDevice != b.GpuSimulationDevice || a.GpuSimulationMode != b.GpuSimulationMode || a.DisableUpdateCheck != b.DisableUpdateCheck ||
			a.DisableHints != b.DisableHints || a.AutoBackupsDisabled != b.AutoBackupsDisabled || a.BackupIntervalMinutes != b.BackupIntervalMinutes;

		static void DrawKeyBindingsScreen()
		{
			DrawScreenTitle("SHORTCUTS", "Click a shortcut, then press the new keys. Backspace clears it.");

			Vector2 resetSize = new(15, 2.9f);
			if (UI.Button("RESET ALL", DesktopTheme.Neutral, new Vector2(ContentLeft + ContentWidth - resetSize.x, ContentTop), resetSize, true, false, false, Anchor.TopLeft))
			{
				EditedAppSettings.ResetKeyBindings();
				shortcutCaptureIndex = -1;
				SaveKeyBindings();
			}

			const float listTop = 5.2f;
			DrawKeyBindingsList(new Vector2(ContentLeft, ContentTop - listTop), new Vector2(ContentWidth + 1.6f, ContentTop - listTop - 1.5f));
		}

		public static void DrawKeyBindingsList(Vector2 topLeft, Vector2 size)
		{
			UI.DrawScrollView(ID_KeyBindingsScrollView, topLeft, size, Anchor.TopLeft, CardScrollTheme, keyBindingsScrollViewDrawer);
			if (shortcutCaptureIndex >= 0) CaptureShortcutInput();
		}

		static void SaveKeyBindings()
		{
			AppSettings settings = Main.ActiveAppSettings;
			settings.KeyBindings = EditedAppSettings.KeyBindings;
			Main.SaveAppSettings(settings);
		}

		static void DrawKeyBindingsScrollView(Vector2 topLeft, float width, bool isLayoutPass)
		{
			const float rowHeight = 2.6f;
			const float rowSpacing = 0.3f;
			const float horizontalPad = 1.2f;
			const float bindingWidth = 20f;
			width -= 1;

			for (int i = 0; i < configurableShortcutActions.Length; i++)
			{
				ShortcutAction action = configurableShortcutActions[i];
				UI.DrawRoundedPanel(topLeft, new Vector2(width, rowHeight), MobileTheme.PanelCol, Anchor.TopLeft);
				Bounds2D rowBounds = UI.PrevBounds;
				DesktopTheme.Text(KeyboardShortcuts.GetActionDisplayName(action), rowBounds.CentreLeft + Vector2.right * horizontalPad, 0.68f, Color.white);

				bool capturing = shortcutCaptureIndex == i;
				string bindingText = capturing ? "PRESS KEYS..." : EditedAppSettings.GetBinding(action).ToDisplayString();
				ButtonTheme bindingTheme = MobileTheme.WithFontScale(DesktopTheme.Toggle(capturing), 0.9f);
				if (UI.Button(bindingText, bindingTheme, rowBounds.CentreRight + Vector2.left * 0.3f, new Vector2(bindingWidth, 2f), true, false, false, Anchor.CentreRight))
				{
					shortcutCaptureIndex = i;
				}

				topLeft += Vector2.down * (rowHeight + rowSpacing);
			}
		}

		static void CaptureShortcutInput()
		{
			if (shortcutCaptureIndex < 0 || shortcutCaptureIndex >= configurableShortcutActions.Length) return;

			ShortcutAction action = configurableShortcutActions[shortcutCaptureIndex];

			if (InputHelper.IsKeyDownThisFrame(KeyCode.Backspace) || InputHelper.IsKeyDownThisFrame(KeyCode.Delete))
			{
				EditedAppSettings.SetBinding(action, new ShortcutBinding(action, KeyCode.None));
				SaveKeyBindings();
				shortcutCaptureIndex = -1;
				return;
			}

			foreach (KeyCode key in (KeyCode[])Enum.GetValues(typeof(KeyCode)))
			{
				if (key == KeyCode.None || IsModifierKey(key) || key.ToString().StartsWith("Mouse", StringComparison.Ordinal)) continue;
				if (!InputHelper.IsKeyDownThisFrame(key)) continue;

				ShortcutBinding binding = new(
					action,
					key,
					InputHelper.CtrlIsHeld,
					InputHelper.ShiftIsHeld,
					InputHelper.AltIsHeld);

				EditedAppSettings.SetBinding(action, binding);
				SaveKeyBindings();
				shortcutCaptureIndex = -1;
				return;
			}
		}

		static bool IsModifierKey(KeyCode key) =>
			key is KeyCode.LeftControl or KeyCode.RightControl or
				KeyCode.LeftShift or KeyCode.RightShift or
				KeyCode.LeftAlt or KeyCode.RightAlt or
				KeyCode.LeftCommand or KeyCode.RightCommand;

		static void DrawNamePopup()
		{
			DrawSettings.UIThemeDLS theme = DrawSettings.ActiveUITheme;

			UI.StartNewLayer();
			UI.DrawFullscreenPanel(theme.MenuBackgroundOverlayCol);

			using (UI.BeginBoundsScope(true))
			{
				Draw.ID panelID = UI.ReservePanel();

				InputFieldTheme inputTheme = theme.ChipNameInputField;

				Vector2 charSize = UI.CalculateTextSize("M", inputTheme.fontSize, inputTheme.font);
				Vector2 padding = new(2, 2);
				Vector2 inputFieldSize = new Vector2(charSize.x * MaxProjectNameLength, charSize.y) + padding * 2;

				string popupTitle = activePopup switch
				{
					PopupKind.NamePopup_NewProject => "NEW PROJECT",
					PopupKind.NamePopup_RenameProject => "RENAME PROJECT",
					PopupKind.NamePopup_DuplicateProject => "DUPLICATE PROJECT",
					_ => "PROJECT"
				};
				Vector2 headerTopLeft = new(UI.Centre.x - inputFieldSize.x / 2f, UI.Centre.y + inputFieldSize.y / 2f + 3.2f);
				SandwiredUI.DrawSectionHeader(popupTitle, headerTopLeft, inputFieldSize.x, true);

				InputFieldState state = UI.InputField(ID_ProjectNameInput, inputTheme, UI.Centre, inputFieldSize, "", Anchor.Centre, padding.x, projectNameValidator, true);

				// Spaces around a name are never meant: "  Clock" would look like Clock in the list.
				string projectName = state.text.Trim();
				bool validProjectName = !string.IsNullOrWhiteSpace(projectName) && SaveUtils.ValidFileName(projectName);
				bool projectNameAlreadyExists = false;
				foreach (string existingProjectName in allProjectNames)
				{
					bool isCurrentProjectCaseOnlyRename =
						activePopup == PopupKind.NamePopup_RenameProject &&
						string.Equals(existingProjectName, SelectedProjectName, StringComparison.Ordinal) &&
						string.Equals(projectName, SelectedProjectName, StringComparison.OrdinalIgnoreCase);

					if (!isCurrentProjectCaseOnlyRename)
					{
						projectNameAlreadyExists |= string.Equals(projectName, existingProjectName, StringComparison.OrdinalIgnoreCase);
					}
				}

				bool unchanged = activePopup == PopupKind.NamePopup_RenameProject && string.Equals(projectName, SelectedProjectName, StringComparison.Ordinal);
				bool canCreateProject = validProjectName && !projectNameAlreadyExists && !unchanged;

				string confirmLabel = activePopup switch
				{
					PopupKind.NamePopup_NewProject => "CREATE",
					PopupKind.NamePopup_RenameProject => "RENAME",
					_ => "COPY"
				};
				MenuHelper.CancelConfirmResult result = MenuHelper.DrawCancelConfirmButtons(UI.PrevBounds.BottomLeft, inputFieldSize.x, true, false, true, canCreateProject, confirmLabel);
				bool cancelButton = result == MenuHelper.CancelConfirmResult.Cancel;
				bool confirmButton = result == MenuHelper.CancelConfirmResult.Confirm;

				if (cancelButton || KeyboardShortcuts.CancelShortcutTriggered)
				{
					state.ClearText();
					activePopup = PopupKind.None;
				}

				if (confirmButton || (canCreateProject && KeyboardShortcuts.ConfirmShortcutTriggered))
				{
					state.ClearText();
					PopupKind kind = activePopup;
					activePopup = PopupKind.None;
					OnNamePopupConfirmed(kind, projectName);
				}

				MenuHelper.DrawReservedMenuPanel(panelID, UI.GetCurrentBoundsScope());
			}
		}

		static void OnNamePopupConfirmed(PopupKind kind, string name)
		{
			if (kind is PopupKind.NamePopup_RenameProject or PopupKind.NamePopup_DuplicateProject)
			{
				if (kind is PopupKind.NamePopup_RenameProject) Saver.RenameProject(SelectedProjectName, name);
				if (kind is PopupKind.NamePopup_DuplicateProject) Saver.DuplicateProject(SelectedProjectName, name);

				RefreshLoadedProjects();
				selectedProjectIndex = -1;
				UI.GetScrollbarState(ID_ProjectsScrollView).scrollY = 0; // scroll to top so selection is visible
			}
			else if (kind is PopupKind.NamePopup_NewProject)
			{
				Main.CreateOrLoadProject(name);
			}
		}

		static void DrawDeleteProjectConfirmationPopup()
		{
			DrawSettings.UIThemeDLS theme = DrawSettings.ActiveUITheme;

			UI.StartNewLayer();
			UI.DrawFullscreenPanel(theme.MenuBackgroundOverlayCol);

			using (UI.BeginBoundsScope(true))
			{
				Draw.ID panelID = UI.ReservePanel();
				const float deleteWidth = 42f;
				SandwiredUI.DrawSectionHeader("DELETE PROJECT", UI.Centre + new Vector2(-deleteWidth / 2f, 6.2f), deleteWidth, true);
				UI.DrawText($"Delete {SelectedProjectName}?", theme.FontRegular, theme.FontSizeRegular * 0.82f, UI.Centre, Anchor.Centre, Color.yellow);

				Vector2 buttonTopLeft = new(UI.Centre.x - deleteWidth / 2f, UI.PrevBounds.Bottom - 1.5f);
				MenuHelper.CancelConfirmResult result = MenuHelper.DrawCancelConfirmButtons(buttonTopLeft, deleteWidth, true, false, confirmLabel: "DELETE", danger: true);
				UI.ModifyPanel(panelID, UI.GetCurrentBoundsScope().Centre, UI.GetCurrentBoundsScope().Size + Vector2.one * 2, SandwiredUI.SurfaceRaised);

				if (result == MenuHelper.CancelConfirmResult.Cancel || KeyboardShortcuts.CancelShortcutTriggered)
				{
					activePopup = PopupKind.None;
				}
				else if (result == MenuHelper.CancelConfirmResult.Confirm)
				{
					Saver.DeleteProject(SelectedProjectName);
					selectedProjectIndex = -1;
					RefreshLoadedProjects();
					activePopup = PopupKind.None;
				}
			}
		}

		static void DrawBackupsPopup()
		{
			if (backupRestoreIndex >= 0 && backupRestoreIndex < backupList.Length)
			{
				DrawRestoreBackupConfirmationPopup();
				return;
			}

			DrawSettings.UIThemeDLS theme = DrawSettings.ActiveUITheme;
			UI.StartNewLayer();
			UI.DrawFullscreenPanel(theme.MenuBackgroundOverlayCol);

			using (UI.BeginBoundsScope(true))
			{
				Draw.ID panelID = UI.ReservePanel();
				const float width = 42f;
				Vector2 topLeft = UI.Centre + new Vector2(-width / 2f, 15.5f);
				SandwiredUI.DrawSectionHeader("BACKUPS", topLeft, width, true);
				Vector2 pos = topLeft + Vector2.down * 3.1f;
				UI.DrawText(SelectedProjectName, theme.FontRegular, theme.FontSizeRegular * 0.78f, pos + new Vector2(width / 2f, 0), Anchor.Centre, Color.white);
				pos.y -= 2.6f;

				if (backupList.Length == 0)
				{
					UI.DrawText("No backups yet.", theme.FontRegular, theme.FontSizeRegular * 0.78f, pos + new Vector2(width / 2f, 0), Anchor.Centre, SandwiredUI.SecondaryText);
					pos.y -= 2.2f;
					UI.DrawText("They are made automatically while a project is open.", theme.FontRegular, theme.FontSizeRegular * 0.66f, pos + new Vector2(width / 2f, 0), Anchor.Centre, SandwiredUI.DimText);
					pos.y -= 2.2f;
				}
				else
				{
					Vector2 buttonSize = new(9f, 2.2f);
					for (int i = 0; i < backupList.Length; i++)
					{
						ProjectBackupInfo backup = backupList[i];
						DesktopTheme.Text(backup.DisplayTime, pos + new Vector2(1.2f, -1.2f), 0.68f, Color.white, Anchor.TextCentreLeft);
						if (UI.Button("RESTORE", DesktopTheme.Neutral, pos + new Vector2(width - 0.6f, -1.2f), buttonSize, true, false, false, Anchor.CentreRight))
						{
							backupRestoreIndex = i;
							backupError = string.Empty;
						}

						pos.y -= 2.7f;
					}
				}

				Vector2 closeSize = new(11f, 2.6f);
				if (UI.Button("CLOSE", theme.ButtonTheme, pos + new Vector2(width / 2f - closeSize.x / 2f, -0.4f), closeSize, true, false, false, Anchor.TopLeft) || KeyboardShortcuts.CancelShortcutTriggered)
				{
					activePopup = PopupKind.None;
					selectedProjectIndex = -1;
				}

				MenuHelper.DrawReservedMenuPanel(panelID, UI.GetCurrentBoundsScope());
			}
		}

		static void DrawRestoreBackupConfirmationPopup()
		{
			DrawSettings.UIThemeDLS theme = DrawSettings.ActiveUITheme;
			ProjectBackupInfo backup = backupList[backupRestoreIndex];
			UI.StartNewLayer();
			UI.DrawFullscreenPanel(theme.MenuBackgroundOverlayCol);

			using (UI.BeginBoundsScope(true))
			{
				Draw.ID panelID = UI.ReservePanel();
				const float width = 42f;
				Vector2 topLeft = UI.Centre + new Vector2(-width / 2f, 9.5f);
				SandwiredUI.DrawSectionHeader("RESTORE BACKUP", topLeft, width, true);
				Vector2 pos = topLeft + Vector2.down * 3.2f;
				UI.DrawText("Restore the project to this backup?", theme.FontRegular, theme.FontSizeRegular * 0.78f, pos + new Vector2(width / 2f, 0), Anchor.Centre, Color.yellow);
				pos.y -= 2.2f;
				UI.DrawText(SelectedProjectName, theme.FontBold, theme.FontSizeRegular * 0.78f, pos + new Vector2(width / 2f, 0), Anchor.Centre, Color.white);
				pos.y -= 2f;
				UI.DrawText(backup.DisplayTime, theme.FontRegular, theme.FontSizeRegular * 0.78f, pos + new Vector2(width / 2f, 0), Anchor.Centre, Color.white);
				pos.y -= 2.2f;
				UI.DrawText("The current state is saved as a backup first.", theme.FontRegular, theme.FontSizeRegular * 0.66f, pos + new Vector2(width / 2f, 0), Anchor.Centre, SandwiredUI.SecondaryText);
				pos.y -= 1.8f;
				if (!string.IsNullOrEmpty(backupError))
				{
					UI.DrawText("Could not restore the backup.", theme.FontRegular, theme.FontSizeRegular * 0.66f, pos + new Vector2(width / 2f, 0), Anchor.Centre, Color.yellow);
					pos.y -= 1.8f;
				}

				MenuHelper.CancelConfirmResult result = MenuHelper.DrawCancelConfirmButtons(pos + new Vector2(0, -0.5f), width, true, false, true, true, "RESTORE", true);
				UI.ModifyPanel(panelID, UI.GetCurrentBoundsScope().Centre, UI.GetCurrentBoundsScope().Size + Vector2.one * 2, SandwiredUI.SurfaceRaised);

				if (result == MenuHelper.CancelConfirmResult.Cancel || KeyboardShortcuts.CancelShortcutTriggered)
				{
					backupRestoreIndex = -1;
					backupError = string.Empty;
				}
				else if (result == MenuHelper.CancelConfirmResult.Confirm)
				{
					if (ProjectBackups.Restore(SelectedProjectName, backup.Name, out string error))
					{
						backupRestoreIndex = -1;
						backupError = string.Empty;
						activePopup = PopupKind.None;
						selectedProjectIndex = -1;
						RefreshLoadedProjects();
					}
					else
					{
						backupError = error;
					}
				}
			}
		}

		static void DrawAboutScreen()
		{
			DrawScreenTitle("ABOUT", $"Sandwired {Main.SandwiredVersion}, {Main.SandwiredLastUpdatedString}");

			string[] lines =
			{
				"A digital logic simulator: start with NAND gates and build up to a computer.",
				"",
				"Sandwired and its simulation engine: @patyczak232323",
				"Based on Digital Logic Sim by Sebastian Lague. The original editor, project",
				"format and UI foundation are kept under the MIT License.",
				"",
				"Sandwired simulates in its own way: the same circuit always does the same",
				"thing, but not always exactly what it does in Digital Logic Sim."
			};

			const float lineHeight = 1.7f;
			Vector2 topLeft = new(ContentLeft, ContentTop - 6);
			UI.DrawRoundedPanel(topLeft, new Vector2(62, lines.Length * lineHeight + 2.4f), MobileTheme.PanelCol, Anchor.TopLeft, 0.45f);
			for (int i = 0; i < lines.Length; i++)
			{
				DesktopTheme.Text(lines[i], topLeft + new Vector2(1.6f, -2f - i * lineHeight), 0.62f, i == 0 ? Color.white : SandwiredUI.SecondaryText);
			}
		}

		static string ResolutionToString(Vector2Int r) => $"{r.x} x {r.y}";

		static void Quit()
		{
			Application.Quit();
		}

		enum MenuScreen
		{
			Main,
			Settings,
			KeyBindings,
			About,
			Cloud
		}

		enum PopupKind
		{
			None,
			DeleteConfirmation,
			Backups,
			NamePopup_RenameProject,
			NamePopup_DuplicateProject,
			NamePopup_NewProject
		}
	}
}
