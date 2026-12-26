using System;
using System.Linq;
using DLS.Description;
using DLS.Game;
using DLS.Game.Updates;
using DLS.SaveSystem;
using DLS.Simulation;
using Seb.Helpers;
using Seb.Helpers.InputHandling;
using Seb.Types;
using Seb.Vis;
using Seb.Vis.UI;
using UnityEngine;

namespace DLS.Graphics
{
	public static class MobileMainMenu
	{
		enum ScreenKind
		{
			Home,
			ProjectActions,
			ProjectName,
			DeleteProject,
			Backups,
			RestoreBackup,
			Settings,
			About,
			Cloud
		}

		enum ProjectNameMode
		{
			New,
			Rename,
			Duplicate
		}

		static readonly UIHandle ID_ProjectName = new("MobileMainMenu_ProjectName");
		static readonly UIHandle ID_ProjectScroll = new("MobileMainMenu_ProjectScroll");
		static readonly UI.ScrollViewDrawElementFunc DrawProjectElementFunc = DrawProjectElement;

		static ScreenKind screen = ScreenKind.Home;
		static ProjectNameMode projectNameMode = ProjectNameMode.New;
		static ProjectDescription[] projects = Array.Empty<ProjectDescription>();
		static int selectedProjectIndex = -1;
		static string status = string.Empty;
		static string[] projectWarnings = Array.Empty<string>();
		static string[] projectSummaries = Array.Empty<string>();
		static ProjectBackupInfo[] backupList = Array.Empty<ProjectBackupInfo>();
		static int backupRestoreIndex = -1;
		static string backupError = string.Empty;

		static bool HasSelectedProject => selectedProjectIndex >= 0 && selectedProjectIndex < projects.Length;
		static string SelectedProjectName => HasSelectedProject ? projects[selectedProjectIndex].ProjectName : string.Empty;

		public static void Draw()
		{
			SandwiredEngine.UpdatePaused();
			UI.DrawFullscreenPanel(SandwiredUI.Screen);

			Rect safe = MobileUI.SafeRectUI;
			DrawHeader(safe);
			if (MainMenu.ProjectsChanged && !IsEditingProject) RefreshAfterSync();

			switch (screen)
			{
				case ScreenKind.Home: DrawHome(safe); break;
				case ScreenKind.ProjectActions: DrawProjectActions(safe); break;
				case ScreenKind.ProjectName: DrawProjectName(safe); break;
				case ScreenKind.DeleteProject: DrawDeleteProject(safe); break;
				case ScreenKind.Backups: DrawBackups(safe); break;
				case ScreenKind.RestoreBackup: DrawRestoreBackup(safe); break;
				case ScreenKind.Settings: DrawMobileSettings(safe); break;
				case ScreenKind.About: DrawAbout(safe); break;
				case ScreenKind.Cloud: DrawCloud(safe); break;
			}
		}

		public static bool IsEditingProject => screen is ScreenKind.ProjectActions or ScreenKind.ProjectName or ScreenKind.DeleteProject or ScreenKind.Backups or ScreenKind.RestoreBackup;

		public static void ShowCloud()
		{
			status = string.Empty;
			screen = ScreenKind.Cloud;
		}

		static void DrawCloud(Rect safe)
		{
			const float pad = 1.4f;
			float top = safe.yMax - 6.4f - 0.8f;
			float bottom = Mathf.Min(MobileUI.KeyboardAwareSafeRectUI.yMin, top - 10) + 0.8f;
			CloudScreens.Draw(Rect.MinMaxRect(safe.xMin + pad, bottom, safe.xMax - pad, top), true);
		}

		static void RefreshAfterSync()
		{
			MainMenu.ProjectsChanged = false;
			RefreshProjects();
		}

		static void DrawHeader(Rect safe)
		{
			DrawSettings.UIThemeDLS theme = DrawSettings.ActiveUITheme;
			Vector2 topLeft = new(safe.xMin, safe.yMax);
			UI.DrawPanel(topLeft, new Vector2(safe.width, 6.4f), SandwiredUI.SurfaceRaised, Anchor.TopLeft);
			Bounds2D bar = UI.PrevBounds;
			UI.DrawLine(bar.BottomLeft, bar.BottomRight, 0.08f, SandwiredUI.Accent);

			if (screen != ScreenKind.Home)
			{
				if (MobileTheme.IconButton("BACK", MobileIcon.Back, MobileTheme.Neutral, bar.CentreLeft + Vector2.right * 0.6f,
					    new Vector2(11.5f, 4.8f), true, Anchor.CentreLeft))
				{
					NavigateBack();
				}
			}

			float titleX = screen == ScreenKind.Home ? bar.Left + 1.2f : bar.Left + 13.3f;
			const float logoSize = 4.6f;
			SandwiredLogo.Draw(new Vector2(titleX + logoSize / 2, bar.Centre.y), logoSize);
			titleX += logoSize + 0.8f;
			// The title is shrunk if needed to leave room for the update button on the right.
			float titleRoom = bar.Right - titleX - (AppUpdater.Current == AppUpdater.State.Available ? 21.4f : 1.2f);
			float titleSize = Mathf.Min(4.7f, 4.7f * titleRoom / UI.CalculateTextSize("SANDWIRED", 4.7f, FontType.Born2bSporty).x);
			UI.DrawText("SANDWIRED", FontType.Born2bSporty, titleSize,
				new Vector2(titleX, bar.Centre.y + 0.15f), Anchor.TextCentreLeft, Color.white);
			if (screen == ScreenKind.Home && !MobileUI.Portrait)
			{
				UI.DrawText("DIGITAL LOGIC SIMULATOR", theme.FontBold, theme.FontSizeRegular * 0.8f,
					new Vector2(UI.PrevBounds.Right + 2f, bar.Centre.y), Anchor.TextCentreLeft, SandwiredUI.SecondaryText);
			}
			if (AppUpdater.Current == AppUpdater.State.Available)
			{
				if (MobileTheme.Button(AppUpdater.ActionLabel, MobileTheme.Primary, bar.CentreRight + Vector2.left * 0.6f, new Vector2(20f, 4.8f), true, Anchor.CentreRight))
				{
					AppUpdater.RunAction();
				}
			}
			else
			{
				// While an update downloads and installs, show its progress instead of the version.
				bool updating = AppUpdater.Current is AppUpdater.State.Downloading or AppUpdater.State.Installing or AppUpdater.State.Failed;
				string text = updating ? AppUpdater.StatusText : $"ANDROID  •  v{Main.SandwiredVersion}";
				UI.DrawText(text, theme.FontRegular, theme.FontSizeRegular * 0.68f,
					bar.CentreRight + Vector2.left * 1.1f, Anchor.TextCentreRight, updating ? Color.white : SandwiredUI.SecondaryText);
			}
		}

		// Home: start a new project on the left, open an existing one on the right with one tap.
		// Upright, the actions sit above the projects.
		static void DrawHome(Rect safe)
		{
			DrawSettings.UIThemeDLS theme = DrawSettings.ActiveUITheme;
			const float pad = 1.4f;
			float top = safe.yMax - 6.4f - pad;
			float bottom = safe.yMin + pad;
			bool portrait = MobileUI.Portrait;
			float leftWidth = portrait ? safe.width - pad * 2 : Mathf.Min(30f, safe.width * 0.34f);
			float x = safe.xMin + pad;

			// ---- Left: actions ----
			float y = top;
			if (MobileTheme.Button("NEW PROJECT", MobileTheme.Primary, new Vector2(x, y), new Vector2(leftWidth, 6f), true, Anchor.TopLeft))
			{
				OpenProjectNameScreen(ProjectNameMode.New);
			}
			y -= 6f + 0.6f;

			float half = (leftWidth - 0.6f) / 2;
			const float buttonHeight = 4.5f;
			if (MobileTheme.Button("GALLERY", MobileTheme.Neutral, new Vector2(x, y), new Vector2(half, buttonHeight), true, Anchor.TopLeft))
			{
				CloudScreens.OpenGallery();
				ShowCloud();
			}
			if (MobileTheme.Button("CLOUD", MobileTheme.Neutral, new Vector2(x + half + 0.6f, y), new Vector2(half, buttonHeight), true, Anchor.TopLeft))
			{
				CloudScreens.OpenAccount();
				ShowCloud();
			}
			y -= buttonHeight + 0.6f;

			if (MobileTheme.Button("SETTINGS", MobileTheme.Neutral, new Vector2(x, y), new Vector2(half, buttonHeight), true, Anchor.TopLeft))
			{
				screen = ScreenKind.Settings;
			}
			if (MobileTheme.Button("ABOUT", MobileTheme.Neutral, new Vector2(x + half + 0.6f, y), new Vector2(half, buttonHeight), true, Anchor.TopLeft))
			{
				screen = ScreenKind.About;
			}
			y -= buttonHeight + 1.4f;

			if (portrait)
			{
				DrawProjectList(theme, x, leftWidth, y, bottom + 4.4f + 1.2f);
				if (MobileTheme.Button("QUIT", MobileTheme.Quiet, new Vector2(x, bottom), new Vector2(half, 4.4f), true, Anchor.BottomLeft))
				{
					Application.Quit();
				}

				DrawStatus(safe, theme);
				return;
			}

			if (UiHints.Enabled)
			{
				string[] tips =
				{
					"Build chips from NAND gates up,",
					"then use them inside bigger chips.",
					"",
					"Drag empty space to move around,",
					"pinch to zoom, and hold a finger on",
					"anything to see all its options."
				};
				foreach (string tip in tips)
				{
					UI.DrawText(tip, theme.FontRegular, theme.FontSizeRegular * 0.6f, new Vector2(x, y), Anchor.TextCentreLeft, MobileTheme.DimTextCol);
					y -= tip.Length == 0 ? 0.8f : 1.75f;
				}
			}

			if (MobileTheme.Button("QUIT", MobileTheme.Quiet, new Vector2(x, bottom), new Vector2(half, 4.4f), true, Anchor.BottomLeft))
			{
				Application.Quit();
			}

			// ---- Right: projects ----
			float listX = x + leftWidth + 2f;
			DrawProjectList(theme, listX, safe.xMax - pad - listX, top, bottom);
			DrawStatus(safe, theme);
		}

		static void DrawProjectList(DrawSettings.UIThemeDLS theme, float x, float width, float top, float bottom)
		{
			UI.DrawText("YOUR PROJECTS", theme.FontBold, theme.FontSizeRegular * 0.72f, new Vector2(x, top - 1f), Anchor.TextCentreLeft, MobileTheme.SecondaryTextCol);
			float listTop = top - 2.6f;

			if (projects.Length == 0)
			{
				UI.DrawText(MobileTheme.Fit("No projects yet: tap NEW PROJECT to start one.", width, 0.66f), theme.FontRegular, theme.FontSizeRegular * 0.66f,
					new Vector2(x, listTop - 2f), Anchor.TextCentreLeft, MobileTheme.DimTextCol);
			}
			else
			{
				UI.DrawScrollView(ID_ProjectScroll, new Vector2(x, listTop), new Vector2(width, listTop - bottom), 0.45f,
					Anchor.TopLeft, theme.ScrollTheme, DrawProjectElementFunc, projects.Length);
			}
		}

		static void DrawProjectElement(Vector2 topLeft, float width, int index, bool isLayoutOnly)
		{
			const float height = 5.4f;
			const float manageWidth = 9f;
			Bounds2D entryBounds = Bounds2D.CreateFromTopLeftAndSize(topLeft, new Vector2(width, height));
			if (isLayoutOnly)
			{
				UI.OverridePreviousBounds(entryBounds);
				return;
			}

			ProjectDescription project = projects[index];
			(bool compatible, string message) = CanOpenProject(project);
			string warning = compatible ? (index < projectWarnings.Length ? projectWarnings[index] : string.Empty) : message;

			// Tapping the row opens the project; MANAGE has rename, duplicate and delete.
			bool open = MobileTheme.Button(string.Empty, MobileTheme.Neutral, topLeft, new Vector2(width - manageWidth - 0.4f, height), true, Anchor.TopLeft);
			Bounds2D row = UI.PrevBounds;
			string name = MobileTheme.Fit(project.ProjectName.ToUpperInvariant(), row.Width - 2f, 0.78f, true);
			MobileTheme.Text(name, row.CentreLeft + new Vector2(1.2f, 0.8f), 0.78f, Color.white, Anchor.TextCentreLeft, true);

			// Below the name: a problem with the project, else its chip count and last save.
			bool hasWarning = !string.IsNullOrEmpty(warning);
			string detail = hasWarning ? warning : index < projectSummaries.Length ? projectSummaries[index] : string.Empty;
			MobileTheme.Text(MobileTheme.Fit(detail, row.Width - 2f, 0.54f), row.CentreLeft + new Vector2(1.2f, -1.15f), 0.54f,
				hasWarning ? MobileTheme.WarningCol : MobileTheme.SecondaryTextCol);

			bool manage = MobileTheme.Button("MANAGE", MobileTheme.Quiet, new Vector2(row.Right + 0.4f, topLeft.y), new Vector2(manageWidth, height), true, Anchor.TopLeft);
			UI.OverridePreviousBounds(entryBounds);

			if (open)
			{
				selectedProjectIndex = index;
				TryOpenProject(project.ProjectName);
			}
			else if (manage)
			{
				selectedProjectIndex = index;
				status = string.Empty;
				screen = ScreenKind.ProjectActions;
			}
		}

		static void DrawProjectActions(Rect safe)
		{
			DrawSettings.UIThemeDLS theme = DrawSettings.ActiveUITheme;
			if (!HasSelectedProject)
			{
				screen = ScreenKind.Home;
				return;
			}

			float width = Mathf.Min(44f, safe.width - 4f);
			float x = safe.center.x - width / 2f;
			float y = safe.yMax - 10f;

			UI.DrawText(SelectedProjectName.ToUpperInvariant(), theme.FontBold, theme.FontSizeRegular * 1.1f, new Vector2(x, y), Anchor.TextCentreLeft, Color.white);
			y -= 2.6f;

			(bool compatible, string message) = CanOpenProject(projects[selectedProjectIndex]);
			string warning = compatible ? (selectedProjectIndex < projectWarnings.Length ? projectWarnings[selectedProjectIndex] : string.Empty) : message;
			if (!string.IsNullOrEmpty(warning))
			{
				UI.DrawText(warning, theme.FontRegular, theme.FontSizeRegular * 0.62f, new Vector2(x, y), Anchor.TextCentreLeft, MobileTheme.WarningCol);
				y -= 2.4f;
			}

			const float h = 5f;
			const float gap = 0.55f;
			if (MobileTheme.Button("OPEN", MobileTheme.Primary, new Vector2(x, y), new Vector2(width, h), compatible, Anchor.TopLeft))
			{
				TryOpenProject(SelectedProjectName);
				return;
			}
			y -= h + gap;

			if (MobileTheme.Button("RENAME", MobileTheme.Neutral, new Vector2(x, y), new Vector2(width, h), compatible, Anchor.TopLeft))
			{
				OpenProjectNameScreen(ProjectNameMode.Rename);
				return;
			}
			y -= h + gap;

			if (MobileTheme.Button("DUPLICATE", MobileTheme.Neutral, new Vector2(x, y), new Vector2(width, h), compatible, Anchor.TopLeft))
			{
				OpenProjectNameScreen(ProjectNameMode.Duplicate);
				return;
			}
			y -= h + gap;

			bool canShare = compatible && !MainMenu.IsExample(SelectedProjectName);
			if (MobileTheme.Button("SHARE", MobileTheme.Neutral, new Vector2(x, y), new Vector2(width, h), canShare, Anchor.TopLeft))
			{
				CloudScreens.OpenShare(SelectedProjectName);
				ShowCloud();
				return;
			}
			y -= h + gap;

			float actionWidth = (width - gap) / 2f;
			if (MobileTheme.Button("BACKUPS", MobileTheme.Neutral, new Vector2(x, y), new Vector2(actionWidth, h), true, Anchor.TopLeft))
			{
				OpenBackups();
				return;
			}
			if (MobileTheme.Button("DELETE", MobileTheme.Danger, new Vector2(x + actionWidth + gap, y), new Vector2(actionWidth, h), true, Anchor.TopLeft))
			{
				status = string.Empty;
				screen = ScreenKind.DeleteProject;
			}

			DrawStatus(safe, theme);
		}

		static void OpenBackups()
		{
			if (!HasSelectedProject) return;
			backupList = ProjectBackups.List(SelectedProjectName);
			backupRestoreIndex = -1;
			backupError = string.Empty;
			status = string.Empty;
			screen = ScreenKind.Backups;
		}

		static void DrawBackups(Rect safe)
		{
			DrawSettings.UIThemeDLS theme = DrawSettings.ActiveUITheme;
			float width = Mathf.Min(62f, safe.width - 4f);
			float x = safe.center.x - width / 2f;
			float y = safe.yMax - 10f;

			UI.DrawText("BACKUPS", theme.FontBold, theme.FontSizeRegular * 1.15f,
				new Vector2(x, y + 2f), Anchor.TextCentreLeft, Color.white);
			UI.DrawText(SelectedProjectName, theme.FontRegular, theme.FontSizeRegular * 0.85f,
				new Vector2(x, y - 0.6f), Anchor.TextCentreLeft, SandwiredUI.SecondaryText);
			y -= 2.6f;

			if (backupList.Length == 0)
			{
				UI.DrawText("No backups yet.", theme.FontRegular, theme.FontSizeRegular * 0.85f,
					new Vector2(x, y), Anchor.TextCentreLeft, SandwiredUI.SecondaryText);
				y -= 2.2f;
				UI.DrawText("They are made automatically while a project is open.", theme.FontRegular, theme.FontSizeRegular * 0.68f,
					new Vector2(x, y), Anchor.TextCentreLeft, SandwiredUI.SecondaryText);
			}
			else
			{
				const float gap = 0.6f;
				float cellWidth = (width - gap) / 2f;
				const float cellHeight = 4.8f;
				for (int i = 0; i < backupList.Length; i++)
				{
					int column = i % 2;
					int row = i / 2;
					Vector2 pos = new(x + column * (cellWidth + gap), y - row * (cellHeight + 0.5f));
					if (MobileTheme.Button(backupList[i].DisplayTime, MobileTheme.Neutral, pos, new Vector2(cellWidth, cellHeight), true, Anchor.TopLeft))
					{
						backupRestoreIndex = i;
						backupError = string.Empty;
						screen = ScreenKind.RestoreBackup;
						return;
					}
				}
			}

			DrawStatus(safe, theme);
		}

		static void DrawRestoreBackup(Rect safe)
		{
			if (!HasSelectedProject || backupRestoreIndex < 0 || backupRestoreIndex >= backupList.Length)
			{
				screen = ScreenKind.Backups;
				return;
			}

			DrawSettings.UIThemeDLS theme = DrawSettings.ActiveUITheme;
			float width = Mathf.Min(58f, safe.width - 4f);
			float x = safe.center.x - width / 2f;
			float y = safe.center.y + 7f;

			UI.DrawText("RESTORE BACKUP", theme.FontBold, theme.FontSizeRegular * 1.15f,
				new Vector2(x, y), Anchor.TextCentreLeft, Color.white);
			y -= 4f;
			UI.DrawText("Restore the project to this backup?", theme.FontRegular, theme.FontSizeRegular * 0.82f,
				new Vector2(x, y), Anchor.TextCentreLeft, Color.yellow);
			y -= 3f;
			UI.DrawText(SelectedProjectName, theme.FontBold, theme.FontSizeRegular * 0.85f,
				new Vector2(x, y), Anchor.TextCentreLeft, Color.white);
			y -= 2.8f;
			UI.DrawText(backupList[backupRestoreIndex].DisplayTime, theme.FontRegular, theme.FontSizeRegular * 0.82f,
				new Vector2(x, y), Anchor.TextCentreLeft, Color.white);
			y -= 3f;
			UI.DrawText("The current state is saved as a backup first.", theme.FontRegular, theme.FontSizeRegular * 0.68f,
				new Vector2(x, y), Anchor.TextCentreLeft, SandwiredUI.SecondaryText);
			y -= 3.2f;
			if (!string.IsNullOrEmpty(backupError))
			{
				UI.DrawText("Could not restore the backup.", theme.FontRegular, theme.FontSizeRegular * 0.68f,
					new Vector2(x, y), Anchor.TextCentreLeft, Color.yellow);
				y -= 2.4f;
			}

			const float gap = 0.6f;
			float bw = (width - gap) / 2f;
			if (MobileTheme.Button("CANCEL", theme.MenuButtonTheme, new Vector2(x, y), new Vector2(bw, 5.4f), true, Anchor.TopLeft))
			{
				screen = ScreenKind.Backups;
				return;
			}
			if (MobileTheme.Button("RESTORE", MobileTheme.Primary, new Vector2(x + bw + gap, y), new Vector2(bw, 5.4f), true, Anchor.TopLeft))
			{
				TryRestoreBackup();
				return;
			}

			DrawStatus(safe, theme);
		}

		static void TryRestoreBackup()
		{
			if (!HasSelectedProject || backupRestoreIndex < 0 || backupRestoreIndex >= backupList.Length) return;
			string name = SelectedProjectName;
			ProjectBackupInfo backup = backupList[backupRestoreIndex];
			try
			{
				if (ProjectBackups.Restore(name, backup.Name, out string error))
				{
					RefreshProjects();
					SelectProjectByName(name);
					backupRestoreIndex = -1;
					backupError = string.Empty;
					status = string.Empty;
					screen = ScreenKind.ProjectActions;
				}
				else
				{
					backupError = error;
				}
			}
			catch (Exception e)
			{
				backupError = e.Message;
				Debug.LogException(e);
			}
		}

		static void DrawProjectName(Rect safe)
		{
			DrawSettings.UIThemeDLS theme = DrawSettings.ActiveUITheme;
			float width = Mathf.Min(62f, safe.width - 4f);
			Rect visible = MobileUI.KeyboardAwareSafeRectUI;
			float centreY = MobileInputBridge.KeyboardVisible ? visible.center.y + 0.5f : safe.center.y + 2f;
			float formTop = Mathf.Min(safe.yMax - 7.1f, centreY + 7f);
			Vector2 topLeft = new(safe.center.x - width / 2f, formTop);

			string title = projectNameMode switch
			{
				ProjectNameMode.New => "NEW PROJECT",
				ProjectNameMode.Rename => "RENAME PROJECT",
				ProjectNameMode.Duplicate => "DUPLICATE PROJECT",
				_ => "PROJECT"
			};
			string confirmLabel = projectNameMode switch
			{
				ProjectNameMode.New => "CREATE",
				ProjectNameMode.Rename => "RENAME",
				ProjectNameMode.Duplicate => "DUPLICATE",
				_ => "CONFIRM"
			};

			UI.DrawText(title, theme.FontBold, theme.FontSizeRegular * 1.15f,
				topLeft, Anchor.TextCentreLeft, Color.white);
			topLeft.y -= 3.1f;

			InputFieldState field = UI.InputField(
				ID_ProjectName,
				theme.ChipNameInputField,
				topLeft,
				new Vector2(width, 6.2f),
				"PROJECT NAME",
				Anchor.TopLeft,
				1.1f,
				ValidateProjectName,
				true);
			string name = field.text.Trim();

			bool conflict = ProjectNameConflicts(name);
			bool sameExactName = projectNameMode == ProjectNameMode.Rename &&
			                     HasSelectedProject &&
			                     string.Equals(name, SelectedProjectName, StringComparison.Ordinal);
			bool valid = name.Length > 0 &&
			             name.Length <= MainMenu.MaxProjectNameLength &&
			             SaveUtils.ValidFileName(name) &&
			             !conflict &&
			             !sameExactName;

			Vector2 buttonPos = UI.PrevBounds.BottomLeft + Vector2.down * 1f;
			float bw = (width - 0.6f) / 2f;

			if (MobileTheme.Button("CANCEL", theme.MenuPopupButtonTheme, buttonPos, new Vector2(bw, 5.3f),
				    true, Anchor.TopLeft))
			{
				field.ClearText();
				NavigateBack();
				return;
			}

			if (MobileTheme.Button(confirmLabel, theme.MainMenuButtonTheme,
				    buttonPos + Vector2.right * (bw + 0.6f), new Vector2(bw, 5.3f),
				    valid, Anchor.TopLeft))
			{
				PerformProjectNameAction(name);
				return;
			}

			string helper = conflict
				? "A project with this name already exists."
				: sameExactName
					? "Enter a different name."
					: "Use up to 20 characters.";
			UI.DrawText(helper, theme.FontRegular, theme.FontSizeRegular * 0.68f,
				buttonPos + Vector2.down * 6.2f, Anchor.TextCentreLeft,
				(conflict || sameExactName) ? Color.yellow : SandwiredUI.SecondaryText);

			DrawStatus(safe, theme);
		}

		static void DrawDeleteProject(Rect safe)
		{
			DrawSettings.UIThemeDLS theme = DrawSettings.ActiveUITheme;
			float width = Mathf.Min(58f, safe.width - 4f);
			float x = safe.center.x - width / 2f;
			float y = safe.center.y + 7f;

			UI.DrawText("DELETE PROJECT", theme.FontBold, theme.FontSizeRegular * 1.15f,
				new Vector2(x, y), Anchor.TextCentreLeft, Color.white);
			y -= 4f;

			UI.DrawText($"Move \"{SelectedProjectName}\" to deleted projects?",
				theme.FontRegular, theme.FontSizeRegular * 0.9f,
				new Vector2(x, y), Anchor.TextCentreLeft, Color.yellow);
			y -= 4.2f;

			float gap = 0.6f;
			float bw = (width - gap) / 2f;
			if (MobileTheme.Button("CANCEL", theme.MenuButtonTheme, new Vector2(x, y), new Vector2(bw, 5.4f),
				    true, Anchor.TopLeft))
			{
				screen = ScreenKind.ProjectActions;
				return;
			}

			if (MobileTheme.Button("DELETE", MobileTheme.Danger,
				    new Vector2(x + bw + gap, y), new Vector2(bw, 5.4f),
				    HasSelectedProject, Anchor.TopLeft))
			{
				DeleteSelectedProject();
			}

			DrawStatus(safe, theme);
		}

		static bool ValidateProjectName(string text)
		{
			if (text.Length > MainMenu.MaxProjectNameLength) return false;
			return !SaveUtils.NameContainsForbiddenChar(text);
		}

		static void DrawMobileSettings(Rect safe)
		{
			DrawSettings.UIThemeDLS theme = DrawSettings.ActiveUITheme;
			float width = Mathf.Min(64f, safe.width - 4f);
			float x = safe.center.x - width / 2f;
			float y = safe.yMax - 10f;
			const float h = 5.2f;

			UI.DrawText("SETTINGS", theme.FontBold, theme.FontSizeRegular * 1.15f,
				new Vector2(x, y + 2f), Anchor.TextCentreLeft, Color.white);

			const float gap = 0.45f;
			float third = (width - gap * 2f) / 3f;

			y -= 1.5f;
			UI.DrawText("SCREEN", theme.FontBold, theme.FontSizeRegular * 0.72f,
				new Vector2(x, y), Anchor.TextCentreLeft, SandwiredUI.SecondaryText);
			y -= 1.6f;
			(string label, MobileUI.Orientation value)[] orientations =
			{
				("TURN WITH PHONE", MobileUI.Orientation.Auto),
				("SIDEWAYS", MobileUI.Orientation.Landscape),
				("UPRIGHT", MobileUI.Orientation.Portrait)
			};
			for (int i = 0; i < orientations.Length; i++)
			{
				(string label, MobileUI.Orientation value) = orientations[i];
				if (MobileTheme.Button(MobileTheme.Fit(label, third - 1f, 0.7f, true), MobileTheme.Toggle(MobileUI.PreferredOrientation == value),
					    new Vector2(x + i * (third + gap), y), new Vector2(third, h), true, Anchor.TopLeft))
					MobileUI.SetOrientation(value);
			}

			y -= h + 2.6f;
			UI.DrawText("FRAME RATE", theme.FontBold, theme.FontSizeRegular * 0.72f,
				new Vector2(x, y), Anchor.TextCentreLeft, SandwiredUI.SecondaryText);

			// Sideways the language has no room for a row of its own: it goes beside the frame rate.
			bool portrait = MobileUI.Portrait;
			float ratesWidth = portrait ? width : width * 0.55f;
			float rateWidth = (ratesWidth - gap * 2f) / 3f;
			int[] rates = { 60, 90, 120 };
			for (int i = 0; i < rates.Length; i++)
			{
				int fps = rates[i];
				if (MobileTheme.Button($"{fps} FPS", MobileTheme.Toggle(MobileUI.TargetFrameRate == fps), new Vector2(x + i * (rateWidth + gap), y - 1.6f),
					    new Vector2(rateWidth, h), true, Anchor.TopLeft))
					MobileUI.SetTargetFrameRate(fps);
			}

			if (portrait) y -= 1.6f + h + 2.6f;
			float languageX = portrait ? x : x + ratesWidth + gap * 4;
			float languageWidth = (x + width - languageX - gap) / 2f;
			UI.DrawText("Language", theme.FontBold, theme.FontSizeRegular * 0.72f,
				new Vector2(languageX, y), Anchor.TextCentreLeft, SandwiredUI.SecondaryText);
			for (int i = 0; i < 2; i++)
			{
				if (MobileTheme.Button(i == 0 ? "English" : "Polski", MobileTheme.Toggle(Language.IsPolish == (i == 1)), new Vector2(languageX + i * (languageWidth + gap), y - 1.6f),
					    new Vector2(languageWidth, h), true, Anchor.TopLeft))
				{
					AppSettings settings = Main.ActiveAppSettings;
					settings.Language = (int)(i == 1 ? Language.Choice.Polish : Language.Choice.English);
					Main.SaveAppSettings(settings);
				}
			}

			y -= 1.6f + h + 2.6f;
			UI.DrawText("UPDATES", theme.FontBold, theme.FontSizeRegular * 0.72f,
				new Vector2(x, y), Anchor.TextCentreLeft, SandwiredUI.SecondaryText);
			y -= 1.6f;
			float half = (width - gap) / 2f;
			bool checkAtStart = !Main.ActiveAppSettings.DisableUpdateCheck;
			if (MobileTheme.Button("CHECK AT START", MobileTheme.Toggle(checkAtStart), new Vector2(x, y), new Vector2(half, h), true, Anchor.TopLeft))
			{
				AppSettings settings = Main.ActiveAppSettings;
				settings.DisableUpdateCheck = !checkAtStart;
				Main.SaveAppSettings(settings);
			}
			string updateLabel = AppUpdater.ActionLabel ?? AppUpdater.StatusText;
			if (MobileTheme.Button(updateLabel, MobileTheme.Neutral, new Vector2(x + half + gap, y), new Vector2(half, h), !AppUpdater.Busy, Anchor.TopLeft))
			{
				AppUpdater.RunAction();
			}

			y -= h + 2.6f;
			UI.DrawText("BACKUPS", theme.FontBold, theme.FontSizeRegular * 0.72f,
				new Vector2(x, y), Anchor.TextCentreLeft, SandwiredUI.SecondaryText);
			y -= 1.6f;
			bool backupsOn = !Main.ActiveAppSettings.AutoBackupsDisabled;
			if (MobileTheme.Button("ON", MobileTheme.Toggle(backupsOn), new Vector2(x, y), new Vector2(half, h), true, Anchor.TopLeft) && !backupsOn)
			{
				AppSettings settings = Main.ActiveAppSettings;
				settings.AutoBackupsDisabled = false;
				Main.SaveAppSettings(settings);
			}
			if (MobileTheme.Button("OFF", MobileTheme.Toggle(!backupsOn), new Vector2(x + half + gap, y), new Vector2(half, h), true, Anchor.TopLeft) && backupsOn)
			{
				AppSettings settings = Main.ActiveAppSettings;
				settings.AutoBackupsDisabled = true;
				Main.SaveAppSettings(settings);
			}
			y -= h + 0.55f;
			int backupMinutes = AppSettings.IsValidBackupInterval(Main.ActiveAppSettings.BackupIntervalMinutes) ? Main.ActiveAppSettings.BackupIntervalMinutes : AppSettings.DefaultBackupIntervalMinutes;
			if (MobileTheme.Button($"Every {backupMinutes} minutes", MobileTheme.Neutral, new Vector2(x, y), new Vector2(width, h), backupsOn, Anchor.TopLeft))
			{
				int choice = Array.IndexOf(AppSettings.BackupIntervalMinutesOptions, backupMinutes);
				AppSettings settings = Main.ActiveAppSettings;
				settings.BackupIntervalMinutes = AppSettings.BackupIntervalMinutesOptions[(choice + 1) % AppSettings.BackupIntervalMinutesOptions.Length];
				Main.SaveAppSettings(settings);
			}
			y -= h + 2.6f;
			UI.DrawText("HINTS", theme.FontBold, theme.FontSizeRegular * 0.72f,
				new Vector2(x, y), Anchor.TextCentreLeft, SandwiredUI.SecondaryText);
			y -= 1.6f;
			bool hintsOn = UiHints.Enabled;
			if (MobileTheme.Button("ON", MobileTheme.Toggle(hintsOn), new Vector2(x, y), new Vector2(half, h), true, Anchor.TopLeft) && !hintsOn)
			{
				AppSettings settings = Main.ActiveAppSettings;
				settings.DisableHints = false;
				Main.SaveAppSettings(settings);
			}
			if (MobileTheme.Button("OFF", MobileTheme.Toggle(!hintsOn), new Vector2(x + half + gap, y), new Vector2(half, h), true, Anchor.TopLeft) && hintsOn)
			{
				AppSettings settings = Main.ActiveAppSettings;
				settings.DisableHints = true;
				Main.SaveAppSettings(settings);
			}
			y -= h + 2.6f;

			if (!UiHints.Enabled) return;
			string[] lines =
			{
				"Tap a part to select it; drag it to move it.",
				"Drag empty space to move around; pinch to zoom.",
				"Hold a finger on anything to see all its options."
			};

			// A phone held sideways has no room for the tips below the buttons; the home screen
			// shows the same tips there.
			if (y - 2f - lines.Length * 2.2f < safe.yMin) return;

			UI.DrawText("TOUCH", theme.FontBold, theme.FontSizeRegular * 0.72f,
				new Vector2(x, y), Anchor.TextCentreLeft, SandwiredUI.SecondaryText);
			y -= 2f;
			foreach (string line in lines)
			{
				UI.DrawText(line, theme.FontRegular, theme.FontSizeRegular * 0.68f, new Vector2(x, y), Anchor.TextCentreLeft, Color.white);
				y -= 2.2f;
			}
		}

		static void DrawAbout(Rect safe)
		{
			DrawSettings.UIThemeDLS theme = DrawSettings.ActiveUITheme;
			// The header already shows the logo.
			float y = safe.yMax - 11f;

			Centred("Independent digital logic simulator", 1, Color.white);
			y -= 1.8f;
			Centred($"Version {Main.SandwiredVersion} ({Main.SandwiredLastUpdatedString})", 0.78f, SandwiredUI.SecondaryText);
			y -= 1.8f;
			Centred("Build logic chips from NAND gates up, then use them inside bigger chips.", 0.78f, SandwiredUI.SecondaryText);
			y -= 0.8f;
			Centred("Based on Digital Logic Sim by Sebastian Lague.", 0.78f, SandwiredUI.SecondaryText);

			if (!AppUpdater.Supported) return;
			y -= 3.8f;
			Centred(AppUpdater.StatusText, 0.78f, Color.white);
			y -= 2.3f;
			string label = AppUpdater.ActionLabel;
			if (label != null && MobileTheme.Button(label, MobileTheme.Primary, new Vector2(safe.center.x, y), new Vector2(26f, 5.2f), true, Anchor.Centre))
			{
				AppUpdater.RunAction();
			}
			if (AppUpdater.Current == AppUpdater.State.Available && AppUpdater.Platform == UpdatePlatform.Android)
			{
				y -= 5f;
				Centred("Sandwired downloads and installs the update, then closes. The first time, Android asks to allow installs from Sandwired.", 0.62f, SandwiredUI.SecondaryText);
			}

			// Upright a phone is too narrow for some of these: they go on in the next line.
			void Centred(string text, float scale, Color colour)
			{
				foreach (string line in MobileTheme.Wrap(text, safe.width - 4f, scale))
				{
					UI.DrawText(line, theme.FontRegular, theme.FontSizeRegular * scale, new Vector2(safe.center.x, y), Anchor.Centre, colour);
					y -= 2.2f;
				}
			}
		}

		static void OpenProjectNameScreen(ProjectNameMode mode)
		{
			projectNameMode = mode;
			status = string.Empty;
			InputFieldState field = UI.GetInputFieldState(ID_ProjectName);
			field.ClearText();

			if (mode == ProjectNameMode.Rename && HasSelectedProject)
			{
				field.SetText(SelectedProjectName);
			}
			else if (mode == ProjectNameMode.Duplicate && HasSelectedProject)
			{
				field.SetText(MainMenu.NameForDuplicate(SelectedProjectName));
			}

			screen = ScreenKind.ProjectName;
		}

		static bool ProjectNameConflicts(string candidate)
		{
			if (string.IsNullOrWhiteSpace(candidate)) return false;

			for (int i = 0; i < projects.Length; i++)
			{
				if (!string.Equals(projects[i].ProjectName, candidate, StringComparison.OrdinalIgnoreCase))
					continue;

				// The project being renamed never conflicts with itself: a case-only change is
				// allowed, and the unchanged name is reported as "Enter a different name".
				bool isProjectBeingRenamed = projectNameMode == ProjectNameMode.Rename && i == selectedProjectIndex;
				if (!isProjectBeingRenamed) return true;
			}

			return false;
		}

		static void PerformProjectNameAction(string name)
		{
			try
			{
				status = string.Empty;
				switch (projectNameMode)
				{
					case ProjectNameMode.New:
						UI.GetInputFieldState(ID_ProjectName).ClearText();
						Main.CreateOrLoadProject(name);
						return;
					case ProjectNameMode.Rename:
					{
						string oldName = SelectedProjectName;
						Saver.RenameProject(oldName, name);
						RefreshProjects();
						SelectProjectByName(name);
						screen = ScreenKind.ProjectActions;
						break;
					}
					case ProjectNameMode.Duplicate:
						Saver.DuplicateProject(SelectedProjectName, name);
						RefreshProjects();
						SelectProjectByName(name);
						screen = ScreenKind.ProjectActions;
						break;
				}

				UI.GetInputFieldState(ID_ProjectName).ClearText();
			}
			catch (Exception e)
			{
				status = e.Message;
				Debug.LogException(e);
			}
		}

		static void DeleteSelectedProject()
		{
			if (!HasSelectedProject) return;

			try
			{
				Saver.DeleteProject(SelectedProjectName);
				RefreshProjects();
				selectedProjectIndex = -1;
				status = string.Empty;
				screen = ScreenKind.Home;
			}
			catch (Exception e)
			{
				status = e.Message;
				Debug.LogException(e);
			}
		}

		static void TryOpenProject(string name)
		{
			try
			{
				if (HasSelectedProject)
				{
					(bool compatible, string message) = CanOpenProject(projects[selectedProjectIndex]);
					if (!compatible)
					{
						status = message;
						return;
					}
				}

				status = string.Empty;
				Main.CreateOrLoadProject(name);
			}
			catch (Exception e)
			{
				Debug.LogException(e);
				UIDrawer.SetActiveMenu(UIDrawer.MenuType.MainMenu);
				status = "This project could not be opened.";
			}
		}

		static (bool compatible, string message) CanOpenProject(ProjectDescription project)
		{
			try
			{
				Main.Version earliestCompatible = Main.Version.Parse(project.DLSVersion_EarliestCompatible);
				bool compatible = Main.DLSVersion.ToInt() >= earliestCompatible.ToInt();
				return (compatible, compatible ? string.Empty : $"Requires version {earliestCompatible} or later.");
			}
			catch
			{
				return (false, "Unrecognized project format.");
			}
		}

		static void RefreshProjects()
		{
			try
			{
				projects = Loader.LoadAllProjectDescriptions();
				projectWarnings = projects.Select(p => Loader.BuiltinNameConflictMessage(Loader.FindBuiltinNameConflicts(p))).ToArray();
				projectSummaries = projects.Select(MainMenu.Summary).ToArray();
				if (selectedProjectIndex >= projects.Length) selectedProjectIndex = -1;
				status = string.Empty;
			}
			catch (Exception e)
			{
				projects = Array.Empty<ProjectDescription>();
				projectWarnings = Array.Empty<string>();
				projectSummaries = Array.Empty<string>();
				selectedProjectIndex = -1;
				status = e.Message;
				Debug.LogException(e);
			}
		}

		static void SelectProjectByName(string name)
		{
			selectedProjectIndex = -1;
			for (int i = 0; i < projects.Length; i++)
			{
				if (string.Equals(projects[i].ProjectName, name, StringComparison.Ordinal))
				{
					selectedProjectIndex = i;
					return;
				}
			}
		}

		static void DrawStatus(Rect safe, DrawSettings.UIThemeDLS theme)
		{
			if (string.IsNullOrWhiteSpace(status)) return;
			UI.DrawText(status, theme.FontRegular, theme.FontSizeRegular * 0.68f,
				new Vector2(safe.center.x, safe.yMin + 1.0f), Anchor.Centre, Color.yellow);
		}

		static void NavigateBack()
		{
			MobileInputBridge.DismissKeyboard();
			status = string.Empty;
			if (screen == ScreenKind.Cloud && CloudScreens.GoBack()) return;

			if (screen == ScreenKind.RestoreBackup)
			{
				screen = ScreenKind.Backups;
				return;
			}

			if (screen == ScreenKind.DeleteProject || screen == ScreenKind.Backups ||
			    (screen == ScreenKind.ProjectName && projectNameMode != ProjectNameMode.New))
			{
				screen = ScreenKind.ProjectActions;
				return;
			}

			screen = ScreenKind.Home;
		}

		public static bool HandleBackButton()
		{
			if (screen == ScreenKind.Home) return false;
			NavigateBack();
			return true;
		}

		public static void OnMenuOpened()
		{
			screen = ScreenKind.Home;
			projectNameMode = ProjectNameMode.New;
			selectedProjectIndex = -1;
			status = string.Empty;
			RefreshProjects();
		}

		public static void Reset()
		{
			screen = ScreenKind.Home;
			projectNameMode = ProjectNameMode.New;
			projects = Array.Empty<ProjectDescription>();
			projectWarnings = Array.Empty<string>();
			projectSummaries = Array.Empty<string>();
			selectedProjectIndex = -1;
			status = string.Empty;
		}
	}
}
