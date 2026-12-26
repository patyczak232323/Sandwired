using System;
using System.Collections.Generic;
using System.Linq;
using DLS.Description;
using DLS.Game;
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
		static int menuOpenedFrame;
		static bool isDraggingScrollbar;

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

				Bounds2D header = SandwiredUI.DrawSectionHeader("FIND CHIP", topLeft, width, true);
				topLeft = header.BottomLeft + Vector2.down * 0.65f;

				// Draw search bar
				UI.InputField(ID_SearchInput, inputTheme, topLeft, inputFieldSize, string.Empty, Anchor.TopLeft, inputFieldTextPad, searchStringValidator, true);
				topLeft = UI.PrevBounds.BottomLeft + Vector2.down * 2;

				// Draw scroll view
				ScrollBarState scrollState = UI.DrawScrollView(ID_Scrollbar, topLeft, new Vector2(width, UI.Height * 0.7f), UILayoutHelper.DefaultSpacing, Anchor.TopLeft, ActiveUITheme.ScrollTheme, drawChipSearchEntry, filteredChipNames.Length);
				isDraggingScrollbar = scrollState.isDragging;

				// Draw background panel
				MenuHelper.DrawReservedMenuPanel(panelID, UI.GetCurrentBoundsScope());
			}

			// ---- keyboard shortcuts ----
			if (KeyboardShortcuts.ConfirmShortcutTriggered)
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
			else if (KeyboardShortcuts.CancelShortcutTriggered || (KeyboardShortcuts.SearchShortcutTriggered && Time.frameCount > menuOpenedFrame))
			{
				UIDrawer.SetActiveMenu(UIDrawer.MenuType.None);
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
			float bottom = safe.yMin + 1.0f;
			float listHeight = Mathf.Max(1f, topLeft.y - bottom);
			ScrollBarState scrollState = UI.DrawScrollView(
				ID_Scrollbar,
				topLeft,
				new Vector2(width, listHeight),
				0.5f,
				Anchor.TopLeft,
				theme.ScrollTheme,
				drawChipSearchEntryMobile,
				filteredChipNames.Length);
			isDraggingScrollbar = scrollState.isDragging;

			HandleMobileShortcuts();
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
				foreach (string chipName in filteredChipNames)
				{
					if (Project.ActiveProject.ViewedChip.CanAddSubchip(chipName))
					{
						UseChip(chipName);
						return;
					}
				}
			}
			else if (KeyboardShortcuts.CancelShortcutTriggered)
			{
				UIDrawer.SetActiveMenu(UIDrawer.MenuType.None);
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

			CreateFilteredChipsList(text.Trim());
			return true;
		}

		public static void OnMenuOpened()
		{
			menuOpenedFrame = Time.frameCount;
			InputFieldState inputField = UI.GetInputFieldState(ID_SearchInput);
			inputField.ClearText();

			allChipNames = Project.ActiveProject.chipLibrary.allChips.Select(c => c.Name).ToArray();
			CreateFilteredChipsList(string.Empty);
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
