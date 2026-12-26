using System;
using System.Collections.Generic;
using System.Linq;
using DLS.Description;
using DLS.Game;
using DLS.SaveSystem;
using Seb.Helpers;
using Seb.Types;
using Seb.Vis;
using Seb.Vis.UI;
using UnityEngine;
using static DLS.Graphics.DrawSettings;

namespace DLS.Graphics
{
	public static class SearchPopup
	{
		static readonly UIHandle ID_SearchInput = new("SearchPopup_SearchInput");
		static readonly UIHandle ID_Scrollbar = new("SearchPopup_Scrollbar");
		static readonly Func<string, bool> searchStringValidator = ValidateSearchInput;

		static string[] allChipNames;
		static string[] filteredChipNames;
		static readonly UI.ScrollViewDrawElementFunc drawChipSearchEntry = DrawChipSearchEntry;
		static readonly UI.ScrollViewDrawElementFunc drawChipSearchEntryMobile = DrawChipSearchEntryMobile;
		static readonly UI.ScrollViewDrawElementFunc drawProjectSearchEntry = DrawProjectSearchEntry;
		static readonly UI.ScrollViewDrawElementFunc drawProjectSearchEntryMobile = DrawProjectSearchEntryMobile;
		static readonly UI.ScrollViewDrawElementFunc drawOtherChipSearchEntry = DrawOtherChipSearchEntry;
		static readonly UI.ScrollViewDrawElementFunc drawOtherChipSearchEntryMobile = DrawOtherChipSearchEntryMobile;
		static int menuOpenedFrame;
		static bool isDraggingScrollbar;

		enum Scope { CurrentProject, OtherProjects, OtherProjectChips }
		static Scope scope;
		static string otherProjectName;
		static string[] allProjectNames = Array.Empty<string>();
		static string[] allOtherChipNames = Array.Empty<string>();
		static string pendingProjectToEnter;
		static string pendingChipToImport;
		static bool openOtherProjectsOnNextOpen;

		static readonly List<string> recentChipNames = new();

		public static void DrawMenu()
		{
			if (MobileUI.IsActive)
			{
				DrawMobileMenu();
				return;
			}

			MenuHelper.DrawBackgroundOverlay();
			Draw.ID panelID = UI.ReservePanel();

			using (UI.BeginBoundsScope(true))
			{
				InputFieldTheme inputTheme = MenuHelper.Theme.ChipNameInputField;
				(Vector2 inputFieldSize, float inputFieldTextPad) = ChipSaveMenu.GetTextInputSize();
				inputFieldSize.x += 6f;

				float height = UI.Height * 0.93f;
				float width = inputFieldSize.x;
				Vector2 topLeft = new(UI.Centre.x - width / 2, height);

				Bounds2D header = SandwiredUI.DrawSectionHeader(ScopeTitle, topLeft, width, true);
				topLeft = header.BottomLeft + Vector2.down * 0.65f;

				// Draw search bar
				UI.InputField(ID_SearchInput, inputTheme, topLeft, inputFieldSize, string.Empty, Anchor.TopLeft, inputFieldTextPad, searchStringValidator, true);
				topLeft = UI.PrevBounds.BottomLeft + Vector2.down * 0.75f;

				const float scopeBarHeight = 2.1f;
				DrawScopeBarDesktop(topLeft, width, scopeBarHeight);
				topLeft = new Vector2(topLeft.x, topLeft.y - scopeBarHeight - 0.5f);

				// Draw scroll view
				UI.ScrollViewDrawElementFunc drawEntry = scope switch
				{
					Scope.OtherProjects => drawProjectSearchEntry,
					Scope.OtherProjectChips => drawOtherChipSearchEntry,
					_ => drawChipSearchEntry
				};
				float listHeight = Mathf.Max(4f, UI.Height * 0.7f - scopeBarHeight);
				ScrollBarState scrollState = UI.DrawScrollView(ID_Scrollbar, topLeft, new Vector2(width, listHeight), UILayoutHelper.DefaultSpacing, Anchor.TopLeft, ActiveUITheme.ScrollTheme, drawEntry, filteredChipNames.Length);
				isDraggingScrollbar = scrollState.isDragging;

				// Draw background panel
				MenuHelper.DrawReservedMenuPanel(panelID, UI.GetCurrentBoundsScope());
			}

			ApplyPendingNavigation();

			// ---- keyboard shortcuts ----
			if (KeyboardShortcuts.ConfirmShortcutTriggered)
			{
				if (scope == Scope.CurrentProject)
				{
					foreach (string chipName in filteredChipNames)
					{
						// Open first openable chip on shift/control+enter
						if ((InputHelper.ShiftIsHeld || InputHelper.CtrlIsHeld) && !Project.ActiveProject.chipLibrary.IsBuiltinChip(chipName))
						{
							OpenChip(chipName);
							return;
						}

						// Use first usable chip on enter
						if (Project.ActiveProject.ViewedChip.CanAddSubchip(chipName))
						{
							UseChip(chipName);
							return;
						}
					}
				}
				else if (scope == Scope.OtherProjects)
				{
					if (filteredChipNames.Length > 0) EnterProject(filteredChipNames[0]);
				}
				else if (filteredChipNames.Length > 0)
				{
					pendingChipToImport = filteredChipNames[0];
					ApplyPendingNavigation();
				}
			}
			else if (KeyboardShortcuts.CancelShortcutTriggered || (KeyboardShortcuts.SearchShortcutTriggered && Time.frameCount > menuOpenedFrame))
			{
				if (scope == Scope.CurrentProject) UIDrawer.SetActiveMenu(UIDrawer.MenuType.None);
				else Back();
			}
		}

		static void DrawMobileMenu()
		{
			MenuHelper.DrawBackgroundOverlay();
			DrawSettings.UIThemeDLS theme = DrawSettings.ActiveUITheme;
			Rect safe = MobileUI.KeyboardAwareSafeRectUI;

			float pad = 1.2f;
			float width = safe.width - pad * 2f;

			Vector2 topLeft = new(safe.xMin + pad, safe.yMax - 6.2f);
			InputFieldTheme inputTheme = theme.ChipNameInputField;
			UI.InputField(ID_SearchInput, inputTheme, topLeft, new Vector2(width, 5.6f),
				"TYPE A NAME", Anchor.TopLeft, 1.2f, searchStringValidator, true);

			topLeft = UI.PrevBounds.BottomLeft + Vector2.down * 0.8f;
			const float scopeBarHeight = 4.2f;
			DrawScopeBarMobile(topLeft, width, scopeBarHeight);
			topLeft = new Vector2(topLeft.x, topLeft.y - scopeBarHeight - 0.5f);
			float bottom = safe.yMin + 1.0f;
			float listHeight = Mathf.Max(1f, topLeft.y - bottom);
			UI.ScrollViewDrawElementFunc drawEntry = scope switch
			{
				Scope.OtherProjects => drawProjectSearchEntryMobile,
				Scope.OtherProjectChips => drawOtherChipSearchEntryMobile,
				_ => drawChipSearchEntryMobile
			};
			ScrollBarState scrollState = UI.DrawScrollView(
				ID_Scrollbar,
				topLeft,
				new Vector2(width, listHeight),
				0.5f,
				Anchor.TopLeft,
				theme.ScrollTheme,
				drawEntry,
				filteredChipNames.Length);
			isDraggingScrollbar = scrollState.isDragging;

			ApplyPendingNavigation();
			HandleMobileShortcuts();
			ApplyPendingNavigation();
		}

		static string ScopeTitle => scope switch
		{
			Scope.OtherProjects => "OTHER PROJECT",
			Scope.OtherProjectChips => "IMPORT CHIP",
			_ => "FIND CHIP"
		};

		static void DrawScopeBarDesktop(Vector2 topLeft, float width, float height)
		{
			if (scope == Scope.CurrentProject)
			{
				if (UI.Button("OTHER PROJECT", ActiveUITheme.ButtonTheme, topLeft, new Vector2(width, height), true, false, false, Anchor.TopLeft))
				{
					EnterOtherProjects();
				}
				return;
			}
			const float backWidth = 8f;
			if (UI.Button("BACK", ActiveUITheme.ButtonTheme, topLeft, new Vector2(backWidth, height), true, false, false, Anchor.TopLeft))
			{
				Back();
				return;
			}
			string label = scope == Scope.OtherProjects ? "CHOOSE A PROJECT" : otherProjectName;
			DesktopTheme.Text(DesktopTheme.Fit(label, width - backWidth - 1.5f, 0.5f, true), new Vector2(topLeft.x + backWidth + 1f, topLeft.y - height / 2), 0.5f, Color.white, Anchor.TextCentreLeft, true);
		}

		static void DrawScopeBarMobile(Vector2 topLeft, float width, float height)
		{
			if (scope == Scope.CurrentProject)
			{
				if (MobileTheme.Button("OTHER PROJECT", MobileTheme.Neutral, topLeft, new Vector2(width, height)))
				{
					EnterOtherProjects();
				}
				return;
			}
			float backWidth = Mathf.Min(10f, width * 0.35f);
			if (MobileTheme.Button("BACK", MobileTheme.Quiet, topLeft, new Vector2(backWidth, height)))
			{
				Back();
				return;
			}
			string label = scope == Scope.OtherProjects ? "CHOOSE A PROJECT" : otherProjectName;
			MobileTheme.Text(MobileTheme.Fit(label, width - backWidth - 0.8f, 0.85f, true), new Vector2(topLeft.x + backWidth + 0.5f, topLeft.y - height / 2), 0.85f, Color.white, Anchor.TextCentreLeft, true);
		}

		static void DrawProjectSearchEntry(Vector2 topLeft, float width, int index, bool isLayoutPass)
		{
			Bounds2D entryBounds = Bounds2D.CreateFromTopLeftAndSize(topLeft, new Vector2(width, ButtonHeight));
			bool offscreen = entryBounds.Top < 0 || entryBounds.Bottom > UI.Height;
			if (!isLayoutPass && !offscreen)
			{
				string projectName = filteredChipNames[index];
				if (UI.Button(projectName, ActiveUITheme.ChipLibraryChipToggleOff, topLeft, new Vector2(width, ButtonHeight), true, false, false, Anchor.TopLeft, true, 1, isDraggingScrollbar))
				{
					pendingProjectToEnter = projectName;
				}
			}
			UI.OverridePreviousBounds(entryBounds);
		}

		static void DrawProjectSearchEntryMobile(Vector2 topLeft, float width, int index, bool isLayoutPass)
		{
			const float rowHeight = 5.2f;
			Bounds2D entryBounds = Bounds2D.CreateFromTopLeftAndSize(topLeft, new Vector2(width, rowHeight));
			if (isLayoutPass)
			{
				UI.OverridePreviousBounds(entryBounds);
				return;
			}
			string projectName = filteredChipNames[index];
			if (MobileTheme.Button(MobileTheme.Fit(projectName, width - 1f, 0.85f, true), MobileTheme.Neutral, topLeft, new Vector2(width, rowHeight)))
			{
				pendingProjectToEnter = projectName;
			}
			UI.OverridePreviousBounds(entryBounds);
		}

		static void DrawOtherChipSearchEntry(Vector2 topLeft, float width, int index, bool isLayoutPass)
		{
			Bounds2D entryBounds = Bounds2D.CreateFromTopLeftAndSize(topLeft, new Vector2(width, ButtonHeight));
			bool offscreen = entryBounds.Top < 0 || entryBounds.Bottom > UI.Height;
			if (!isLayoutPass && !offscreen)
			{
				string chipName = filteredChipNames[index];
				const float buttonWidth = 9f;
				float nameWidth = width - buttonWidth - DefaultButtonSpacing;
				UI.Button(chipName, ActiveUITheme.ChipLibraryChipToggleOff, topLeft, new Vector2(nameWidth, ButtonHeight), true, false, false, Anchor.TopLeft, true, 1, true);
				bool alreadyHere = Project.ActiveProject.chipLibrary.HasChip(chipName);
				Vector2 importTopLeft = topLeft + Vector2.right * (nameWidth + DefaultButtonSpacing);
				if (UI.Button("IMPORT", ActiveUITheme.ButtonTheme, importTopLeft, new Vector2(buttonWidth, ButtonHeight), !alreadyHere, false, false, Anchor.TopLeft, true, 1, isDraggingScrollbar))
				{
					pendingChipToImport = chipName;
				}
			}
			UI.OverridePreviousBounds(entryBounds);
		}

		static void DrawOtherChipSearchEntryMobile(Vector2 topLeft, float width, int index, bool isLayoutPass)
		{
			const float rowHeight = 5.2f;
			Bounds2D entryBounds = Bounds2D.CreateFromTopLeftAndSize(topLeft, new Vector2(width, rowHeight));
			if (isLayoutPass)
			{
				UI.OverridePreviousBounds(entryBounds);
				return;
			}
			string chipName = filteredChipNames[index];
			bool alreadyHere = Project.ActiveProject.chipLibrary.HasChip(chipName);
			const float gap = 0.35f;
			const float actionWidth = 10f;
			float nameWidth = width - actionWidth - gap;
			if (MobileTheme.Button(MobileTheme.Fit(chipName, nameWidth - 0.4f, 0.85f, true), MobileTheme.Neutral, topLeft, new Vector2(nameWidth, rowHeight), !alreadyHere))
			{
				pendingChipToImport = chipName;
			}
			float x = topLeft.x + nameWidth + gap;
			if (MobileTheme.Button("IMPORT", MobileTheme.Primary, new Vector2(x, topLeft.y), new Vector2(actionWidth, rowHeight), !alreadyHere))
			{
				pendingChipToImport = chipName;
			}
			UI.OverridePreviousBounds(entryBounds);
		}

		static void ApplyPendingNavigation()
		{
			if (pendingProjectToEnter != null)
			{
				string projectName = pendingProjectToEnter;
				pendingProjectToEnter = null;
				EnterProject(projectName);
			}
			if (pendingChipToImport != null)
			{
				string chipName = pendingChipToImport;
				pendingChipToImport = null;
				if (Project.ActiveProject.ImportChipFromProject(otherProjectName, chipName))
				{
					allChipNames = Project.ActiveProject.chipLibrary.allChips.Select(c => c.Name).ToArray();
				}
			}
		}

		static void EnterOtherProjects()
		{
			scope = Scope.OtherProjects;
			otherProjectName = null;
			allOtherChipNames = Array.Empty<string>();
			List<string> names = new();
			Project current = Project.ActiveProject;
			foreach (ProjectDescription projectDescription in Loader.LoadAllProjectDescriptions())
			{
				if (ChipDescription.NameMatch(projectDescription.ProjectName, current.description.ProjectName)) continue;
				if (!names.Exists(n => ChipDescription.NameMatch(n, projectDescription.ProjectName))) names.Add(projectDescription.ProjectName);
			}
			names.Sort(StringComparer.OrdinalIgnoreCase);
			allProjectNames = names.ToArray();
			ClearSearchAndRefresh();
		}

		static void EnterProject(string projectName)
		{
			ProjectDescription source;
			try
			{
				source = Loader.LoadProjectDescription(projectName);
			}
			catch (Exception)
			{
				return;
			}
			scope = Scope.OtherProjectChips;
			otherProjectName = source.ProjectName;
			allOtherChipNames = (source.AllCustomChipNames ?? Array.Empty<string>())
				.Distinct(ChipDescription.NameComparer)
				.OrderBy(n => n, StringComparer.OrdinalIgnoreCase)
				.ToArray();
			ClearSearchAndRefresh();
		}

		static void Back()
		{
			if (scope == Scope.OtherProjectChips)
			{
				EnterOtherProjects();
			}
			else if (scope == Scope.OtherProjects)
			{
				scope = Scope.CurrentProject;
				otherProjectName = null;
				allOtherChipNames = Array.Empty<string>();
				ClearSearchAndRefresh();
			}
		}

		static void ClearSearchAndRefresh()
		{
			UI.GetInputFieldState(ID_SearchInput).ClearText();
			RefreshFilteredList(string.Empty);
		}

		static void RefreshFilteredList(string searchString)
		{
			if (scope == Scope.CurrentProject)
			{
				CreateFilteredChipsList(searchString);
				return;
			}
			string[] names = scope == Scope.OtherProjects ? allProjectNames : allOtherChipNames;
			if (string.IsNullOrWhiteSpace(searchString))
			{
				filteredChipNames = names;
				return;
			}
			filteredChipNames = names
				.Select(name => (name, score: SearchRanking.Score(name, searchString)))
				.Where(entry => entry.score != SearchRanking.NoMatch)
				.OrderByDescending(entry => entry.score)
				.ThenBy(entry => entry.name, StringComparer.OrdinalIgnoreCase)
				.Select(entry => entry.name)
				.ToArray();
		}

		static void DrawChipSearchEntryMobile(Vector2 topLeft, float width, int index, bool isLayoutPass)
		{
			const float rowHeight = 5.2f;
			Bounds2D entryBounds = Bounds2D.CreateFromTopLeftAndSize(topLeft, new Vector2(width, rowHeight));
			if (isLayoutPass)
			{
				UI.OverridePreviousBounds(entryBounds);
				return;
			}

			string chipName = filteredChipNames[index];
			Project project = Project.ActiveProject;

			const float gap = 0.35f;
			const float actionWidth = 10f;
			bool canOpen = !project.chipLibrary.IsBuiltinChip(chipName);
			float nameWidth = width - actionWidth * 2 - gap * 2;

			string displayName = project.chipLibrary.IsGlobalChip(chipName) ? chipName + "  [ALL PROJECTS]" : chipName;
			bool canPlace = project.ViewedChip.CanAddSubchip(chipName);

			// Tapping the name places the chip, the same as PLACE.
			if (UI.Button(displayName, MobileTheme.Neutral, topLeft, new Vector2(nameWidth, rowHeight), canPlace, false, false, Anchor.TopLeft, true, 1f, false, false))
			{
				UseChip(chipName);
				return;
			}

			float x = topLeft.x + nameWidth + gap;
			if (MobileTheme.Button("PLACE", MobileTheme.Primary, new Vector2(x, topLeft.y), new Vector2(actionWidth, rowHeight), canPlace))
			{
				UseChip(chipName);
				return;
			}
			x += actionWidth + gap;

			// Opens a saved chip for editing; built-in chips have nothing to open.
			if (MobileTheme.Button("EDIT", MobileTheme.Quiet, new Vector2(x, topLeft.y), new Vector2(actionWidth, rowHeight), canOpen))
			{
				OpenChip(chipName);
				return;
			}

			UI.OverridePreviousBounds(entryBounds);
		}

		static void HandleMobileShortcuts()
		{
			if (KeyboardShortcuts.ConfirmShortcutTriggered)
			{
				if (scope == Scope.CurrentProject)
				{
					foreach (string chipName in filteredChipNames)
					{
						if (Project.ActiveProject.ViewedChip.CanAddSubchip(chipName))
						{
							UseChip(chipName);
							return;
						}
					}
				}
				else if (scope == Scope.OtherProjects)
				{
					if (filteredChipNames.Length > 0) EnterProject(filteredChipNames[0]);
				}
				else if (filteredChipNames.Length > 0)
				{
					pendingChipToImport = filteredChipNames[0];
				}
			}
			else if (KeyboardShortcuts.CancelShortcutTriggered)
			{
				if (scope == Scope.CurrentProject) UIDrawer.SetActiveMenu(UIDrawer.MenuType.None);
				else Back();
			}
		}

		static void DrawChipSearchEntry(Vector2 topLeft, float width, int index, bool isLayoutPass)
		{
			Bounds2D entryBounds = Bounds2D.CreateFromTopLeftAndSize(topLeft, new Vector2(width, ButtonHeight));
			bool offscreen = entryBounds.Top < 0 || entryBounds.Bottom > UI.Height;

			if (!isLayoutPass && !offscreen)
			{
				string chipName = filteredChipNames[index];
				const float nameWidth = 22f;

				// Draw chip name (drawn as non-interactive button)
				ButtonTheme nameTheme = ActiveUITheme.ChipLibraryChipToggleOff;
				string displayName = Project.ActiveProject.chipLibrary.IsGlobalChip(chipName) ? chipName + "  [GLOBAL]" : chipName;
				UI.Button(displayName, nameTheme, topLeft, new Vector2(nameWidth, ButtonHeight), true, false, false, Anchor.TopLeft, true, 1, true);

				// Draw buttons
				Vector2 buttonsTopLeft = topLeft + Vector2.right * (nameWidth + DefaultButtonSpacing);
				float buttonsWidth = width - (buttonsTopLeft.x - topLeft.x);
				bool canPlaceChip = Project.ActiveProject.ViewedChip.CanAddSubchip(chipName);
				bool canOpenChip = !Project.ActiveProject.chipLibrary.IsBuiltinChip(chipName);


				bool isStarred = Project.ActiveProject.description.IsStarred(chipName, false);
				int buttonIndex = MenuHelper.DrawButtonTriplet("USE", "OPEN", isStarred ? "UN-STAR" : "STAR", buttonsTopLeft, buttonsWidth, false, canPlaceChip, canOpenChip, true);


				if (buttonIndex == 0) UseChip(chipName);
				else if (buttonIndex == 1) OpenChip(chipName);
				else if (buttonIndex == 2)
				{
					Project.ActiveProject.SetStarred(chipName, !isStarred, false);
				}
			}

			// Override bounds so can skip drawing if offscreen or in layout pass
			UI.OverridePreviousBounds(entryBounds);
		}

		static void CreateFilteredChipsList(string searchString)
		{
			// Empty search string, so show all chips
			if (string.IsNullOrWhiteSpace(searchString))
			{
				// Remove deleted/renamed chip names from recent chips list
				for (int i = recentChipNames.Count - 1; i >= 0; i--)
				{
					if (!Project.ActiveProject.chipLibrary.HasChip(recentChipNames[i])) recentChipNames.RemoveAt(i);
				}

				// Get all chip names, with recently opened chips (or those used from the search menu) orderered first; thereafter alphabetically
				HashSet<string> remainingChipNames = new(allChipNames);
				remainingChipNames.ExceptWith(recentChipNames);

				List<string> sortedList = remainingChipNames.ToList();
				sortedList.Sort();
				sortedList.Reverse();
				sortedList.AddRange(recentChipNames);
				sortedList.Reverse();
				filteredChipNames = sortedList.ToArray();
				return;
			}

			string searchString_Lenient = LenientString(searchString);

			// Priority 1) exact match from start of name
			HashSet<string> startsWith = new(allChipNames.Where(s => s.StartsWith(searchString, ChipDescription.NameComparison)));
			// Priority 2) match from start of name, but more lenient by ignoring things like spaces and dashes
			HashSet<string> startsWith_Lenient = new(allChipNames.Where(s => LenientString(s).StartsWith(searchString_Lenient, ChipDescription.NameComparison)));
			// Priority 3) exact match from anywhere in name
			HashSet<string> contains = new(allChipNames.Where(s => s.Contains(searchString, ChipDescription.NameComparison)));
			// Todo: fuzzy search?

			startsWith_Lenient.ExceptWith(startsWith);
			contains.ExceptWith(startsWith);
			contains.ExceptWith(startsWith_Lenient);

			List<string> all = ToSortedList(startsWith);
			all.AddRange(ToSortedList(startsWith_Lenient));
			all.AddRange(ToSortedList(contains));
			filteredChipNames = all.ToArray();

			static string LenientString(string s)
			{
				// Ignore easily misremembered aspects of name, like spaces and dashes
				return s.Replace("-", "").Replace(" ", "");
			}

			static List<string> ToSortedList(HashSet<string> set)
			{
				List<string> list = set.ToList();
				list.Sort((a, b) => a.Length.CompareTo(b.Length));
				return list;
			}
		}

		static bool ValidateSearchInput(string text)
		{
			if (Time.frameCount == menuOpenedFrame) return false;
			if (!ChipSaveMenu.ValidateChipNameInput(text)) return false;

			RefreshFilteredList(text.Trim());
			return true;
		}

		public static void OnMenuOpened()
		{
			menuOpenedFrame = Time.frameCount;
			InputFieldState inputField = UI.GetInputFieldState(ID_SearchInput);
			inputField.ClearText();
			scope = Scope.CurrentProject;
			otherProjectName = null;
			allOtherChipNames = Array.Empty<string>();
			pendingProjectToEnter = null;
			pendingChipToImport = null;
			allChipNames = Project.ActiveProject.chipLibrary.allChips.Select(c => c.Name).ToArray();
			RefreshFilteredList(string.Empty);
			if (openOtherProjectsOnNextOpen)
			{
				openOtherProjectsOnNextOpen = false;
				EnterOtherProjects();
			}
		}

		public static void OpenOtherProjects()
		{
			openOtherProjectsOnNextOpen = true;
			UIDrawer.SetActiveMenu(UIDrawer.MenuType.Search);
		}

		public static void UseChip(string chipName)
		{
			AddRecentChip(chipName);
			Project.ActiveProject.controller.CancelEverything();
			DesktopPartsPanel.ClearArmed();
			MobilePalette.ClearArmed();
			Project.ActiveProject.controller.StartPlacing(chipName);
			UIDrawer.SetActiveMenu(UIDrawer.MenuType.None);
		}


		public static void OpenChip(string chipName)
		{
			Project project = Project.ActiveProject;

			if (project.ActiveChipHasUnsavedChanges())
			{
				UnsavedChangesPopup.OpenPopup(OpenChipIfConfirmed);
			}
			else
			{
				OpenChipIfConfirmed(true);
			}

			void OpenChipIfConfirmed(bool confirm)
			{
				if (confirm)
				{
					project.LoadDevChipOrCreateNewIfDoesntExist(chipName);
					UIDrawer.SetActiveMenu(UIDrawer.MenuType.None);
				}
			}
		}

		public static void AddRecentChip(string chipName)
		{
			recentChipNames.Remove(chipName);
			recentChipNames.Add(chipName);
		}

		public static void ClearRecentChips() => recentChipNames.Clear();

		public static bool IsRecentChip(string chipName) => recentChipNames.Exists(n => ChipDescription.NameMatch(n, chipName));

		public static void Reset()
		{
		}
	}
}
