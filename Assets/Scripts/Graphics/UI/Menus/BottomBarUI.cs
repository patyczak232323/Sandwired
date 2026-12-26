using System;
using System.Collections.Generic;
using DLS.Description;
using DLS.Game;
using Seb.Helpers;
using Seb.Types;
using Seb.Vis;
using Seb.Vis.UI;
using UnityEngine;

namespace DLS.Graphics
{
	public static class BottomBarUI
	{
		public const float barHeight = 3;
		const float padY = 0.3f;
		const float buttonSpacing = 0.25f;
		const float buttonHeight = barHeight - padY * 2;
		const string defaultOtherChipsCollectionName = "OTHER";

		static readonly string[] menuButtonNames =
		{
			"NEW CHIP",
			"SAVE CHIP",
			"FIND CHIP",
			"LIBRARY",
			"SETTINGS",
			"SIM DIAGNOSTICS",
			"EXPORT",
			"SHORTCUTS",
			"MAIN MENU"
		};

		const int NewChipButtonIndex = 0;
		const int SaveChipButtonIndex = 1;
		const int FindChipButtonIndex = 2;
		const int LibraryButtonIndex = 3;
		const int OptionsButtonIndex = 4;
		const int DiagnosticsButtonIndex = 5;
		const int ExportButtonIndex = 6;
		const int ShortcutsButtonIndex = 7;
		const int QuitButtonIndex = 8;

		// ---- State ----
		static float scrollX;
		static float chipBarTotalWidthLastFrame;
		static bool isDraggingChipBar;
		static float mouseDragPrev;
		static bool closeActiveCollectionMultiModeExit;

		static int collectionInteractFrame;
		static ChipCollection activeCollection;
		static Vector2 collectionPopupBottomLeft;
		static Bounds2D barBounds_ScreenSpace;

		// ---- Dragging ----
		// A chip or collection pressed in the bar, or a chip pressed in an open collection, is
		// picked up once the mouse has moved a little. Over the bar the other buttons make room
		// where it would go; let go there, it takes that place among the starred items (or goes
		// into the collection it is held over). Over an open collection it takes a new place in
		// it. Over the board the chip itself follows the mouse and is placed where it is let go.
		const float chipDragThresholdPixels = 8f;
		const float EdgeScrollSpeed = 18f;
		const float PopupOpenSeconds = 0.16f;
		const string GapKey = "\u0001gap";
		static string dragName;
		static string dragLabel;
		static bool dragIsCollection;
		static bool dragFromPopup;
		static bool dragActive;
		static bool dragPlacing;
		static Vector2 dragStartScreen;
		static Vector2 dragGrab; // from the mouse to the bottom left of the button it was taken from
		static float dragWidth;
		static ChipCollection chipDragDropTarget;
		static float popupLineLeft;
		static float popupLineWidth;
		static float chipDragDropTargetLeft;
		static int barSlot = -1; // where among the starred items it would go, counted without it
		static int popupGap = -1; // where in the open collection it would go
		static float popupLineY = float.NaN;
		static Bounds2D popupBounds; // the open collection, as last drawn
		static bool popupShown;
		static float popupReveal;
		static ChipCollection popupRevealFor;

		// A chip dragged over the bar from the parts panel.
		static string panelDragChip;
		static int panelDragFrame = -1;
		static int panelSlot = -1;
		static ChipCollection panelDropTarget;
		static float panelDropTargetLeft;

		// Where each starred button is drawn, from the start of the row, and how wide it is: the
		// buttons slide to new places instead of jumping.
		static readonly Dictionary<string, float> slidX = new();
		static readonly Dictionary<string, float> buttonWidths = new();

		static bool MenuButtonsAndShortcutsEnabled => Project.ActiveProject.CanEditViewedChip;

		// Chip buttons in the bar and its collection popups, sized like the rest of the editor's bars.
		static ButtonTheme ChipTheme
		{
			get
			{
				ButtonTheme theme = DrawSettings.ActiveUITheme.ChipButton;
				theme.fontSize *= 0.78f;
				return theme;
			}
		}

		public static void DrawUI(Project project)
		{
			DrawBottomBar(project);

			if (UIDrawer.ActiveMenu is UIDrawer.MenuType.BottomBarMenuPopup or UIDrawer.MenuType.None)
			{
				HandleKeyboardShortcuts();
			}
		}

		// The menu opened from MENU in the top bar, drawn over everything below it.
		public static void DrawMenuPopup()
		{
			if (UIDrawer.ActiveMenu == UIDrawer.MenuType.BottomBarMenuPopup) DrawPopupMenu();
		}

		static void DrawPopupMenu()
		{
			// Sized like the rest of the top bar.
			ButtonTheme theme = DrawSettings.ActiveUITheme.MenuPopupButtonTheme;
			theme.fontSize *= 0.7f;
			const float textPadX = 0.75f;
			const float columnGap = 2.2f;

			float maxLabelWidth = 0;
			float maxShortcutWidth = 0;
			for (int i = 0; i < menuButtonNames.Length; i++)
			{
				maxLabelWidth = Mathf.Max(maxLabelWidth, UI.CalculateTextSize(menuButtonNames[i], theme.fontSize, theme.font).x);
				string shortcut = GetMenuShortcutText(i);
				if (!string.IsNullOrEmpty(shortcut))
				{
					maxShortcutWidth = Mathf.Max(maxShortcutWidth, Draw.CalculateTextBoundsSize(shortcut.AsSpan(), theme.fontSize, theme.font).x);
				}
			}

			float menuWidth = textPadX * 2 + maxLabelWidth + columnGap + maxShortcutWidth;
			Vector2 pos = new(DesktopToolbar.MenuButtonLeft, UI.Height - DesktopLayout.TopBarHeight - buttonSpacing * 2);
			Vector2 size = new(menuWidth, 2.1f);
			Draw.ID panelID = UI.ReservePanel();

			using (UI.BeginBoundsScope(true))
			{
				for (int i = 0; i < menuButtonNames.Length; i++)
				{
					bool buttonEnabled = MenuButtonsAndShortcutsEnabled || i is QuitButtonIndex or OptionsButtonIndex or DiagnosticsButtonIndex or ExportButtonIndex or ShortcutsButtonIndex;
					bool pressed = UI.Button(
						menuButtonNames[i],
						theme,
						pos,
						size,
						buttonEnabled,
						false,
						false,
						Anchor.TopLeft,
						true,
						textPadX);

					Bounds2D buttonBounds = UI.PrevBounds;
					string shortcut = GetMenuShortcutText(i);
					if (!string.IsNullOrEmpty(shortcut))
					{
						Color shortcutCol = new(0.66f, 0.68f, 0.74f, buttonEnabled ? 1f : 0.6f);
						UI.DrawText(
							shortcut,
							theme.font,
							theme.fontSize,
							buttonBounds.CentreRight + Vector2.left * textPadX,
							Anchor.TextCentreRight,
							shortcutCol);
						UI.OverridePreviousBounds(buttonBounds);
					}

					if (pressed) ButtonPressed(i);
					pos = buttonBounds.BottomLeft;
				}

				// The same frame as the other menus: an accent line along the top.
				Bounds2D uiBounds = UI.GetCurrentBoundsScope();
				Bounds2D panelBounds = Bounds2D.Grow(uiBounds, buttonSpacing * 2);
				UI.ModifyPanel(panelID, panelBounds, SandwiredUI.SurfaceRaised);
				SandwiredUI.DrawFrame(panelBounds);
			}

			// Close if clicked nothing or pressed esc
			if (UIDrawer.ActiveMenu is UIDrawer.MenuType.BottomBarMenuPopup)
			{
				if (InputHelper.IsAnyMouseButtonDownThisFrame_IgnoreConsumed() && Time.frameCount != DesktopToolbar.MenuToggleFrame)
				{
					UIDrawer.SetActiveMenu(UIDrawer.MenuType.None);
				}

				if (KeyboardShortcuts.CancelShortcutTriggered)
				{
					UIDrawer.SetActiveMenu(UIDrawer.MenuType.None);
				}
			}

			void ButtonPressed(int i)
			{
				if (i == NewChipButtonIndex) CreateNewChip();
				else if (i == SaveChipButtonIndex) OpenSaveMenu();
				else if (i == FindChipButtonIndex) OpenSearchMenu();
				else if (i == LibraryButtonIndex) OpenLibraryMenu();
				else if (i == OptionsButtonIndex) OpenPreferencesMenu();
				else if (i == DiagnosticsButtonIndex) OpenDiagnosticsMenu();
				else if (i == ExportButtonIndex) ExportMenu.Open(Project.ActiveProject.ActiveDevChipName);
				else if (i == ShortcutsButtonIndex) UIDrawer.SetActiveMenu(UIDrawer.MenuType.ShortcutsHelp);
				else if (i == QuitButtonIndex) ExitToMainMenu();
			}
		}

		static string speedNow = string.Empty;
		static float speedNowTime = -1;

		// At the right end of the bar: whether the simulation runs and how fast. Clicking it opens
		// the preferences, where the speed is set. Returns its left edge.
		static float DrawSimulationStatus(Project project, bool inOtherMenu)
		{
			if (speedNowTime < 0 || Time.unscaledTime - speedNowTime > 0.5f || Time.unscaledTime < speedNowTime)
			{
				speedNow = SimulationSpeed.FormatHz(SimulationSpeed.ClockHz(project.simAvgTicksPerSec, project.stepsPerClockTransition));
				speedNowTime = Time.unscaledTime;
			}

			string target = SimulationSpeed.FormatTarget(project.targetTicksPerSecond, project.stepsPerClockTransition);
			string text = project.simPaused ? "PAUSED" : $"{speedNow} Hz";
			string detail = project.simPaused ? string.Empty : $"of {target}";
			Color col = project.simPaused ? SandwiredUI.PausedText : SandwiredUI.RunningText;

			const float scale = 0.56f;
			const float detailScale = 0.46f;
			// Room for a few more digits, so the bar does not move with every reading.
			float width = Mathf.Max(13, 3.4f + DesktopTheme.TextWidth(text, scale, true) + (detail.Length > 0 ? 0.7f + DesktopTheme.TextWidth(detail, detailScale) : 0));
			Vector2 topLeft = new(UI.Width - 0.4f - width, barHeight - padY);
			if (DesktopTheme.Button(string.Empty, DesktopTheme.Quiet, topLeft, new Vector2(width, buttonHeight), !inOtherMenu)) OpenPreferencesMenu();
			Bounds2D bounds = UI.PrevBounds;

			UI.DrawCircle(bounds.CentreLeft + Vector2.right * 1.2f, 0.32f, col);
			DesktopTheme.Text(text, bounds.CentreLeft + Vector2.right * 2.2f, scale, Color.white, Anchor.TextCentreLeft, true);
			if (detail.Length > 0) DesktopTheme.Text(detail, bounds.CentreRight + Vector2.left * 0.9f, detailScale, SandwiredUI.DimText, Anchor.TextCentreRight);
			UI.OverridePreviousBounds(bounds);
			if (!inOtherMenu) DesktopTheme.Hint("Clock speed now, of the speed set", KeyboardShortcuts.GetBindingDisplayString(ShortcutAction.Preferences));
			return topLeft.x;
		}

		static string GetMenuShortcutText(int buttonIndex)
		{
			return buttonIndex switch
			{
				NewChipButtonIndex => KeyboardShortcuts.GetBindingDisplayString(ShortcutAction.CreateNewChip),
				SaveChipButtonIndex => KeyboardShortcuts.GetBindingDisplayString(ShortcutAction.Save),
				FindChipButtonIndex => KeyboardShortcuts.GetBindingDisplayString(ShortcutAction.Search),
				LibraryButtonIndex => KeyboardShortcuts.GetBindingDisplayString(ShortcutAction.ChipLibrary),
				OptionsButtonIndex => KeyboardShortcuts.GetBindingDisplayString(ShortcutAction.Preferences),
				ShortcutsButtonIndex => KeyboardShortcuts.GetBindingDisplayString(ShortcutAction.ShortcutsHelp),
				QuitButtonIndex => KeyboardShortcuts.GetBindingDisplayString(ShortcutAction.QuitToMainMenu),
				_ => string.Empty
			};
		}

		static void DrawBottomBar(Project project)
		{
			chipDragDropTarget = null;
			popupGap = -1;
			Bounds2D bounds_UISpace = new(Vector2.zero, new Vector2(UI.Width, barHeight));
			barBounds_ScreenSpace = UI.UIToScreenSpace(bounds_UISpace);

			UpdateDrag(project);

			bool inOtherMenu = !(UIDrawer.ActiveMenu is UIDrawer.MenuType.BottomBarMenuPopup or UIDrawer.MenuType.None);
			DrawSettings.UIThemeDLS theme = DrawSettings.ActiveUITheme;
			// If mouse is over context menu, then ignore inputs (don't want to actually disable the buttons because the grey-out effect is distracting here)
			// Also if middle mouse is held, as may be dragging the bar so don't want to select buttons, and while something is dragged.
			bool ignoreInputs = ContextMenu.HasFocus() || InputHelper.IsMouseHeld(MouseButton.Middle) || dragActive;
			bool isRightClick = InputHelper.IsMouseDownThisFrame(MouseButton.Right);
			if (closeActiveCollectionMultiModeExit && !KeyboardShortcuts.MultiModeHeld)
			{
				closeActiveCollectionMultiModeExit = false;
				activeCollection = null;
			}

			UI.DrawPanel(bounds_UISpace, theme.StarredBarCol);
			UI.DrawLine(bounds_UISpace.TopLeft, bounds_UISpace.TopRight, 0.06f, MobileTheme.LineCol);

			// Starred chips and collections, after a label saying what the bar holds.
			const string label = "STARRED";
			const float labelScale = 0.42f;
			DesktopTheme.Text(label, new Vector2(1f, barHeight / 2), labelScale, SandwiredUI.DimText, Anchor.TextCentreLeft, true);
			float chipsLeft = 1f + DesktopTheme.TextWidth(label, labelScale, true) + 0.8f;
			float statusLeft = DrawSimulationStatus(project, inOtherMenu) - buttonSpacing;
			ButtonTheme buttonTheme = ChipTheme;
			Vector2 mouse = UI.ScreenToUISpace(InputHelper.MousePos);
			bool overBar = MouseIsOverBar();

			bool panelDrag = panelDragFrame == Time.frameCount && panelDragChip != null;
			if (!panelDrag)
			{
				panelSlot = -1;
				panelDropTarget = null;
			}

			using (UI.CreateMaskScopeMinMax(new Vector2(chipsLeft, 0), new Vector2(statusLeft, barHeight)))
			{
				bool chipButtonsEnabled = !inOtherMenu && project.CanEditViewedChip;

				// -- Chip bar drag/scroll input --
				if (overBar)
				{
					const float scrollSensitivity = 2;
					scrollX += Maths.AbsoluteMax(InputHelper.MouseScrollDelta.x, InputHelper.MouseScrollDelta.y) * -scrollSensitivity;
					if (InputHelper.IsMouseDownThisFrame(MouseButton.Middle))
					{
						isDraggingChipBar = true;
						mouseDragPrev = mouse.x;
					}
				}

				if (isDraggingChipBar)
				{
					scrollX += mouse.x - mouseDragPrev;
					mouseDragPrev = mouse.x;
					if (InputHelper.IsMouseUpThisFrame(MouseButton.Middle))
					{
						isDraggingChipBar = false;
					}
				}

				// Something held near either end of the row scrolls it.
				bool holding = (dragActive && !dragPlacing) || panelDrag;
				if (holding && overBar)
				{
					float dt = Mathf.Min(Time.unscaledDeltaTime, 0.1f);
					if (mouse.x < chipsLeft + 1.5f) scrollX += EdgeScrollSpeed * dt;
					else if (mouse.x > statusLeft - 1.5f) scrollX -= EdgeScrollSpeed * dt;
				}

				// -- Layout --
				float chipButtonRegionWidth = statusLeft - chipsLeft;
				scrollX = Mathf.Clamp(scrollX, Mathf.Min(0, chipButtonRegionWidth - chipBarTotalWidthLastFrame), 0);
				float rowLeft = chipsLeft + scrollX;
				List<StarredItem> starred = project.description.StarredList;

				// What is held over the row, and whether the row makes room for it.
				string heldName = dragActive ? dragName : panelDrag ? panelDragChip : null;
				bool heldIsCollection = dragActive && dragIsCollection;
				int heldIndex = heldName != null && !(dragActive && dragFromPopup) ? project.description.StarredIndex(heldName, heldIsCollection) : -1;
				bool makingRoom = heldName != null && overBar && !dragPlacing;
				float heldWidth = dragActive ? dragWidth : panelDrag ? MeasureButton(panelDragChip, false) : 0;
				float heldCentre = (dragActive ? mouse.x + dragGrab.x + dragWidth / 2 : mouse.x) - rowLeft;

				// First the row as it is without the held item: where the held item would go, and
				// which collection, if any, it is held over (the middle half of its button).
				int slot = 0;
				ChipCollection into = null;
				float intoLeft = 0;
				if (makingRoom)
				{
					float x = 0;
					for (int i = 0; i < starred.Count; i++)
					{
						if (i == heldIndex) continue;
						StarredItem item = starred[i];
						float w = WidthOf(item);
						if (x + w / 2 < heldCentre) slot++;

						bool canTakeChip = item.IsCollection && !heldIsCollection && !(dragFromPopup && activeCollection != null && ChipDescription.NameMatch(item.Name, activeCollection.Name));
						float mouseInRow = mouse.x - rowLeft;
						if (canTakeChip && mouseInRow >= x + w * 0.25f && mouseInRow <= x + w * 0.75f)
						{
							into = project.description.FindCollection(item.Name);
							intoLeft = rowLeft + x;
						}

						x += w + buttonSpacing;
					}

					if (into != null) slot = -1;
				}
				else slot = -1;

				if (panelDrag)
				{
					panelSlot = slot;
					panelDropTarget = into;
					panelDropTargetLeft = intoLeft;
				}
				else
				{
					barSlot = slot;
					chipDragDropTarget = into;
					chipDragDropTargetLeft = intoLeft;
				}

				// -- Draw --
				float gapWidth = heldWidth + buttonSpacing;
				float buttonX = 0;
				int visible = 0;
				bool openedItemContextMenu = false;
				for (int i = 0; i < starred.Count; i++)
				{
					bool isHeld = i == heldIndex;
					if (isHeld && makingRoom) continue;
					if (slot >= 0 && visible == slot)
					{
						DrawGap(rowLeft, buttonX, heldWidth);
						buttonX += gapWidth;
					}

					StarredItem item = starred[i];
					string key = Key(item);
					float drawX = slidX.TryGetValue(key, out float shown) ? UIMotion.Follow(shown, buttonX) : buttonX;
					slidX[key] = drawX;

					bool isToggledOpenCollection = activeCollection != null && ChipDescription.NameMatch(item.Name, activeCollection.Name);
					string buttonName = item.GetDisplayStringForBottomBar(isToggledOpenCollection);
					float textOffsetX = item.IsCollection ? -0.2f : 0;
					Vector2 buttonPos = new(rowLeft + drawX, padY);
					Vector2 buttonSize = new(item.IsCollection ? 0 : 0.5f, buttonHeight);

					// The held button stays faded where it was while it is away from the row.
					bool canAdd = item.IsCollection || project.ViewedChip.CanAddSubchip(buttonName);
					bool pressed = UI.Button(buttonName, buttonTheme, buttonPos, buttonSize, chipButtonsEnabled && canAdd && !isHeld, true, false, Anchor.BottomLeft, textOffsetX: textOffsetX, ignoreInputs: ignoreInputs);
					Bounds2D itemBounds = UI.PrevBounds;
					buttonWidths[key] = itemBounds.Width;

					if (into != null && item.IsCollection && ChipDescription.NameMatch(item.Name, into.Name)) DrawDropTargetOutline(itemBounds);

					if (pressed)
					{
						if (item.IsCollection)
						{
							ChipCollection newActiveCollection = project.description.FindCollection(item.Name);
							// Take first item from collection without opening (the first that can go in this chip)
							string first = KeyboardShortcuts.TakeFirstFromCollectionModifierHeld
								? newActiveCollection?.Chips.Find(name => project.chipLibrary.HasChip(name) && project.ViewedChip.CanAddSubchip(name))
								: null;
							if (first != null)
							{
								project.controller.CancelEverything();
								DesktopPartsPanel.ClearArmed();
								MobilePalette.ClearArmed();
								project.controller.StartPlacing(first);
								activeCollection = null;
							}
							// Open collection in popup
							else
							{
								collectionPopupBottomLeft = new Vector2(itemBounds.Left, barHeight);
								activeCollection = newActiveCollection == activeCollection ? null : newActiveCollection;
								collectionInteractFrame = Time.frameCount;
								closeActiveCollectionMultiModeExit = false;
								BeginDrag(item.Name, buttonName, true, false, itemBounds);
							}
						}
						else
						{
							BeginDrag(item.Name, buttonName, false, false, itemBounds);
						}
					}
					else if (isRightClick && UI.MouseInsideBounds(itemBounds))
					{
						ContextMenu.OpenBottomBarContextMenu(item.Name, item.IsCollection, false);
						openedItemContextMenu = true;
					}

					buttonX += itemBounds.Width + buttonSpacing;
					visible++;
				}

				if (slot >= 0 && visible == slot)
				{
					DrawGap(rowLeft, buttonX, heldWidth);
					buttonX += gapWidth;
				}

				if (slot < 0) slidX.Remove(GapKey);

				// Record total width of all buttons to be used as scroll bounds for the next frame
				chipBarTotalWidthLastFrame = buttonX;

				if (isRightClick && overBar && !openedItemContextMenu && !ContextMenu.IsOpen && !dragActive)
				{
					ContextMenu.OpenBottomBarBackgroundContextMenu();
				}
			}

			DrawCollectionsPopup();
			FinalizeDrag(project);
		}

		static string Key(StarredItem item) => (item.IsCollection ? "c\n" : "s\n") + item.Name;

		static float WidthOf(StarredItem item)
		{
			if (buttonWidths.TryGetValue(Key(item), out float width)) return width;
			width = MeasureButton(item.GetDisplayStringForBottomBar(false), item.IsCollection);
			buttonWidths[Key(item)] = width;
			return width;
		}

		// How wide a bar button for this text is, without drawing it.
		static float MeasureButton(string text, bool isCollection)
		{
			using (UI.BeginBoundsScope(draw: false))
			{
				UI.Button(text, ChipTheme, Vector2.zero, new Vector2(isCollection ? 0 : 0.5f, buttonHeight), false, true, false, Anchor.BottomLeft);
				return UI.PrevBounds.Width;
			}
		}

		// The room made for a held button: a dark slot where it would go.
		static void DrawGap(float rowLeft, float x, float width)
		{
			float drawX = slidX.TryGetValue(GapKey, out float shown) ? UIMotion.Follow(shown, x) : x;
			slidX[GapKey] = drawX;
			UI.DrawRoundedPanel(new Vector2(rowLeft + drawX, padY), new Vector2(width, buttonHeight), ColHelper.Darken(DrawSettings.ActiveUITheme.StarredBarCol, 0.05f), Anchor.BottomLeft);
			Bounds2D gap = UI.PrevBounds;
			DesktopTheme.Outline(gap, SandwiredUI.Accent * 0.9f, 0.07f);
		}


		// Where a held chip would go in the open collection; painted again over the held card.
		static void PaintPopupLine()
		{
			if (float.IsNaN(popupLineY)) return;
			UI.DrawRoundedPanel(new Vector2(popupLineLeft, popupLineY), new Vector2(popupLineWidth, 0.14f), SandwiredUI.Accent, Anchor.CentreLeft, 0.07f);
			UI.DrawCircle(new Vector2(popupLineLeft, popupLineY), 0.2f, SandwiredUI.Accent);
		}

		static void DrawCollectionsPopup()
		{
			bool shownLastFrame = popupShown && popupRevealFor == activeCollection;
			popupShown = false;
			if (activeCollection == null || activeCollection.Chips.Count <= 0)
			{
				popupRevealFor = null;
				return;
			}

			DrawSettings.UIThemeDLS theme = DrawSettings.ActiveUITheme;

			// It unrolls upwards out of the bar when it opens.
			if (popupRevealFor != activeCollection)
			{
				popupRevealFor = activeCollection;
				popupReveal = 0;
			}

			popupReveal = Mathf.MoveTowards(popupReveal, 1, UIMotion.Step(PopupOpenSeconds));
			float revealTop = barHeight + (UI.Height - barHeight) * UIMotion.EaseOut(popupReveal);

			int firstButtonIndex = activeCollection.Chips.Count - 1;
			int pressedIndex = -1;
			Bounds2D pressedBounds = default;
			Vector2 layoutOrigin = collectionPopupBottomLeft + new Vector2(0, 0);
			bool expandLeft = layoutOrigin.x > UI.HalfWidth;
			bool isFirstPartial = true;
			bool openedContextMenu = false;
			Bounds2D allBounds = Bounds2D.CreateEmpty();
			Vector2 mouse = UI.ScreenToUISpace(InputHelper.MousePos);
			bool dropping = shownLastFrame && dragActive && !dragIsCollection && !dragPlacing && UI.MouseInsideBounds(popupBounds);
			float lineY = float.NaN;
			Vector2 lineLeft = default;
			float lineWidth = 0;

			using (UI.CreateMaskScopeMinMax(new Vector2(0, barHeight), new Vector2(UI.Width, revealTop)))
			{
				while (firstButtonIndex >= 0)
				{
					Bounds2D collectionBounds = default;
					int numButtonsToDraw = 0;

					// Layout pass: calculate draw bounds (stop before going past top of screen)
					using (UI.BeginBoundsScope(draw: false))
					{
						Vector2 buttonLayoutPos = layoutOrigin;

						for (int i = firstButtonIndex; i >= 0; i--)
						{
							string chipName = activeCollection.Chips[i];
							UI.Button(chipName, ChipTheme, buttonLayoutPos, new Vector2(0, buttonHeight), false, true, false, Anchor.BottomLeft, false, 0);
							buttonLayoutPos = UI.PrevBounds.TopLeft + Vector2.up * buttonSpacing;

							// Stop if approaching top of screen (we'll draw the rest of the collection starting on a new line)
							if (buttonLayoutPos.y > UI.Height - 0.1f) break;

							collectionBounds = UI.GetCurrentBoundsScope();
							numButtonsToDraw++;
						}
					}

					if (expandLeft && !isFirstPartial)
					{
						collectionBounds = Bounds2D.Translate(collectionBounds, Vector2.left * collectionBounds.Width);
					}

					// Draw the collections (or as much as fit vertically), as well as a background panel
					Bounds2D panelBounds = Bounds2D.Grow(collectionBounds, buttonSpacing * 2);
					panelBounds = new Bounds2D(new Vector2(panelBounds.Min.x, barHeight), panelBounds.Max);
					UI.DrawPanel(panelBounds, theme.StarredBarCol);
					allBounds = Bounds2D.Grow(allBounds, panelBounds);

					// Draw pop-up buttons, the first chip at the top
					Vector2 bottomLeft = collectionBounds.BottomLeft;
					int endIndex = firstButtonIndex - numButtonsToDraw + 1;
					ButtonTheme chipTheme = ChipTheme;
					DevChipInstance viewedChip = Project.ActiveProject.ViewedChip;
					bool ignoreInputs = ContextMenu.HasFocus() || dragActive;
					for (int i = firstButtonIndex; i >= endIndex; i--)
					{
						const float offsetX = 0.55f;
						string chipName = activeCollection.Chips[i];
						bool held = dragActive && dragFromPopup && ChipDescription.NameMatch(chipName, dragName);
						bool enabled = viewedChip.CanAddSubchip(chipName) && !held;
						if (UI.Button(chipName, chipTheme, bottomLeft, new Vector2(collectionBounds.Width, buttonHeight), enabled, false, false, Anchor.BottomLeft, true, offsetX, ignoreInputs))
						{
							pressedIndex = i;
							pressedBounds = UI.PrevBounds;
						}
						else if (InputHelper.IsMouseDownThisFrame(MouseButton.Right) && UI.MouseInsideBounds(UI.PrevBounds))
						{
							ContextMenu.OpenBottomBarContextMenu(chipName, false, true);
							openedContextMenu = true;
						}

						// Where a chip held over this one would go: above it or below it.
						Bounds2D b = UI.PrevBounds;
						if (dropping && mouse.x >= b.Left && mouse.x <= b.Right && mouse.y <= b.Top + buttonSpacing / 2 && mouse.y >= b.Bottom - buttonSpacing / 2)
						{
							bool above = mouse.y > b.Centre.y;
							popupGap = above ? i : i + 1;
							lineY = above ? b.Top + buttonSpacing / 2 : b.Bottom - buttonSpacing / 2;
							lineLeft = new Vector2(b.Left, lineY);
							lineWidth = b.Width;
						}

						bottomLeft = UI.PrevBounds.TopLeft + Vector2.up * buttonSpacing;
					}

					// Prepare for next part of the collection (if not all did fit on the screen)
					firstButtonIndex -= numButtonsToDraw;
					layoutOrigin = expandLeft ? panelBounds.BottomLeft : panelBounds.BottomRight;
					isFirstPartial = false;
				}

				// The line where a held chip would go.
				if (!float.IsNaN(lineY))
				{
					popupLineY = float.IsNaN(popupLineY) ? lineY : UIMotion.Follow(popupLineY, lineY, 30);
					popupLineLeft = lineLeft.x;
					popupLineWidth = lineWidth;
					PaintPopupLine();
				}
				else popupLineY = float.NaN;
			}

			popupBounds = allBounds;
			popupShown = true;

			if (!openedContextMenu)
			{
				if (pressedIndex != -1)
				{
					string chipName = activeCollection.Chips[pressedIndex];
					BeginDrag(chipName, chipName, false, true, pressedBounds);
				}
				else if (KeyboardShortcuts.CancelShortcutTriggered || (InputHelper.IsAnyMouseButtonDownThisFrame_IgnoreConsumed() && Time.frameCount != collectionInteractFrame && dragName == null) || UIDrawer.ActiveMenu != UIDrawer.MenuType.None)
				{
					activeCollection = null;
				}
			}
		}

		// Over the open collection, as it was drawn last frame.
		static bool MouseOverPopup() => popupShown && UI.MouseInsideBounds(popupBounds);

		static void BeginDrag(string name, string label, bool isCollection, bool fromPopup, Bounds2D bounds)
		{
			if (string.IsNullOrWhiteSpace(name)) return;

			dragName = name;
			dragLabel = label;
			dragIsCollection = isCollection;
			dragFromPopup = fromPopup;
			dragActive = false;
			dragPlacing = false;
			dragStartScreen = InputHelper.MousePos;
			dragGrab = bounds.BottomLeft - UI.ScreenToUISpace(InputHelper.MousePos);
			dragWidth = isCollection || fromPopup ? MeasureButton(isCollection ? label : name, isCollection) : bounds.Width;
			chipDragDropTarget = null;
		}

		// Picks the pressed button up once the mouse has moved far enough, and over the board
		// turns a held chip into the chip itself, following the mouse.
		static void UpdateDrag(Project project)
		{
			if (dragName == null) return;

			if (!dragActive)
			{
				Vector2 delta = InputHelper.MousePos - dragStartScreen;
				if (!InputHelper.IsMouseHeld(MouseButton.Left) || delta.sqrMagnitude < chipDragThresholdPixels * chipDragThresholdPixels) return;
				dragActive = true;
				// A dragged chip replaces whatever was armed in a parts panel.
				project.controller.CancelEverything();
				DesktopPartsPanel.ClearArmed();
				MobilePalette.ClearArmed();
				// A collection that is moved does not stay open.
				if (dragIsCollection) activeCollection = null;
			}

			if (!InputHelper.IsMouseHeld(MouseButton.Left)) return;

			Vector2 mouse = UI.ScreenToUISpace(InputHelper.MousePos);
			bool overBoard = !MouseIsOverBar() && !MouseOverPopup() && DesktopLayout.BoardRectUI.Contains(mouse);
			bool canPlace = !dragIsCollection && project.CanEditViewedChip && project.chipLibrary.HasChip(dragName) && project.ViewedChip.CanAddSubchip(dragName);
			if (overBoard && canPlace)
			{
				if (!dragPlacing)
				{
					project.controller.CancelEverything();
					DesktopPartsPanel.ClearArmed();
					MobilePalette.ClearArmed();
					project.controller.StartPlacing(dragName);
					SearchPopup.AddRecentChip(dragName);
					dragPlacing = true;
				}
			}
			else if (dragPlacing)
			{
				project.controller.CancelEverything();
				dragPlacing = false;
			}
		}

		static void FinalizeDrag(Project project)
		{
			if (dragName == null) return;

			if (KeyboardShortcuts.CancelShortcutTriggered)
			{
				if (dragPlacing) project.controller.CancelEverything();
				ClearChipCategoryDrag();
				return;
			}

			if (!InputHelper.IsMouseUpThisFrame(MouseButton.Left)) return;

			string chipName = dragName;
			bool sourceWasPopup = dragFromPopup;
			Vector2 mouse = UI.ScreenToUISpace(InputHelper.MousePos);

			if (!dragActive)
			{
				// A click: the chip follows the mouse, to be placed with a click on the board.
				if (!dragIsCollection && project.chipLibrary.HasChip(chipName))
				{
					// A click on another chip replaces what is being placed; it never adds to it.
					project.controller.CancelEverything();
					DesktopPartsPanel.ClearArmed();
					MobilePalette.ClearArmed();
					project.controller.StartPlacing(project.chipLibrary.GetChipDescription(chipName));

					if (sourceWasPopup && KeyboardShortcuts.MultiModeHeld)
					{
						closeActiveCollectionMultiModeExit = true;
					}
					else
					{
						activeCollection = null;
					}
				}
			}
			else if (dragPlacing)
			{
				bool overBoard = !MouseIsOverBar() && !MouseOverPopup() && DesktopLayout.BoardRectUI.Contains(mouse);
				if (overBoard) project.controller.TryFinishPlacing(); // overlapping something: it stays on the mouse to be placed with a click
				else project.controller.CancelEverything();
				if (sourceWasPopup && !KeyboardShortcuts.MultiModeHeld) activeCollection = null;
			}
			else if (chipDragDropTarget != null)
			{
				MoveChipToCollection(project, chipName, chipDragDropTarget, chipDragDropTarget.Chips.Count, !sourceWasPopup, chipDragDropTargetLeft);
			}
			else if (popupGap >= 0 && activeCollection != null)
			{
				MoveChipToCollection(project, chipName, activeCollection, popupGap, !sourceWasPopup, collectionPopupBottomLeft.x);
			}
			else if (MouseIsOverBar() && barSlot >= 0)
			{
				if (sourceWasPopup)
				{
					ExtractChipToStandaloneBar(project, chipName);
					PutStarAt(project, chipName, false, barSlot);
				}
				else PutStarAt(project, dragName, dragIsCollection, barSlot);
			}

			ClearChipCategoryDrag();
		}

		// Stars an item (if it is not already) and puts it at a place in the bar, counted among the
		// other starred items.
		static void PutStarAt(Project project, string name, bool isCollection, int slot)
		{
			bool changed = false;
			int from = project.description.StarredIndex(name, isCollection);
			if (from < 0)
			{
				project.SetStarred(name, true, isCollection, autoSave: false);
				from = project.description.StarredList.Count - 1;
				changed = true;
			}

			int gap = slot >= from ? slot + 1 : slot;
			changed |= project.description.MoveStarred(from, gap);
			if (changed) project.SaveCurrentProjectDescription();
		}

		// A chip dragged from the parts panel is over the bar this frame.
		public static void ShowDragFromPanel(string chipName)
		{
			panelDragChip = chipName;
			panelDragFrame = Time.frameCount;
		}

		// The chip dragged from the parts panel was let go over the bar: it is starred where the
		// bar made room for it, or goes into the collection it was held over.
		public static void DropFromPanel(Project project, string chipName)
		{
			if (panelDropTarget != null)
			{
				MoveChipToCollection(project, chipName, panelDropTarget, panelDropTarget.Chips.Count, false, panelDropTargetLeft);
			}
			else if (panelSlot >= 0)
			{
				PutStarAt(project, chipName, false, panelSlot);
			}

			panelSlot = -1;
			panelDropTarget = null;
			panelDragChip = null;
		}

		static void ExtractChipToStandaloneBar(Project project, string chipName)
		{
			ChipCollection other = GetOrCreateDefaultCollection(project);
			bool modified = false;

			// A standalone bottom-bar chip still belongs to the library's OTHER
			// collection so the invariant "every chip belongs to a collection"
			// remains intact.
			foreach (ChipCollection collection in project.description.ChipCollections)
			{
				if (collection == other) continue;

				for (int i = collection.Chips.Count - 1; i >= 0; i--)
				{
					if (ChipDescription.NameMatch(collection.Chips[i], chipName))
					{
						collection.Chips.RemoveAt(i);
						modified = true;
					}
				}
			}

			bool inOther = other.Chips.Exists(name => ChipDescription.NameMatch(name, chipName));
			if (!inOther)
			{
				other.Chips.Add(chipName);
				modified = true;
			}

			if (!project.description.IsStarred(chipName, false))
			{
				project.SetStarred(chipName, true, false, autoSave: false);
				modified = true;
			}

			if (modified) project.SaveCurrentProjectDescription();

			activeCollection = null;
			closeActiveCollectionMultiModeExit = false;
		}

		static ChipCollection GetOrCreateDefaultCollection(Project project)
		{
			foreach (ChipCollection collection in project.description.ChipCollections)
			{
				if (ChipDescription.NameMatch(collection.Name, defaultOtherChipsCollectionName))
				{
					return collection;
				}
			}

			ChipCollection created = new(defaultOtherChipsCollectionName);
			project.description.ChipCollections.Add(created);
			return created;
		}

		// Puts a chip into a gap of a collection (it leaves the one it was in) and opens that
		// collection to show where it went. A chip that was starred on its own is not any more
		// when it was dragged from the bar.
		static void MoveChipToCollection(Project project, string chipName, ChipCollection target, int gap, bool removeStandaloneStar, float popupLeft)
		{
			bool modified = project.description.MoveChipToCollection(chipName, target, gap);

			if (removeStandaloneStar && project.description.IsStarred(chipName, false))
			{
				project.SetStarred(chipName, false, false, autoSave: false);
				modified = true;
			}

			if (modified)
			{
				project.SaveCurrentProjectDescription();
			}

			if (activeCollection != target) collectionPopupBottomLeft = new Vector2(popupLeft, barHeight);
			activeCollection = target;
			collectionInteractFrame = Time.frameCount;
			closeActiveCollectionMultiModeExit = false;
		}

		static void DrawDropTargetOutline(Bounds2D bounds)
		{
			Color col = DrawSettings.ActiveUITheme.ChipLibraryCollectionToggleOn.buttonCols.normal;
			const float thickness = 0.09f;
			UI.DrawLine(bounds.BottomLeft, bounds.TopLeft, thickness, col);
			UI.DrawLine(bounds.TopLeft, bounds.TopRight, thickness, col);
			UI.DrawLine(bounds.TopRight, bounds.BottomRight, thickness, col);
			UI.DrawLine(bounds.BottomRight, bounds.BottomLeft, thickness, col);
			UI.OverridePreviousBounds(bounds);
		}

		// The held button, under the mouse; over the bar it stays in the row. Drawn last, above
		// everything. Over the board the chip itself follows the mouse instead.
		public static void DrawDragGhost()
		{
			if (!dragActive || dragPlacing || dragName == null) return;

			ButtonTheme theme = ChipTheme;
			Vector2 mouse = UI.ScreenToUISpace(InputHelper.MousePos);
			Vector2 bottomLeft = mouse + dragGrab;
			if (MouseIsOverBar() && chipDragDropTarget == null) bottomLeft.y = padY;
			Vector2 size = new(dragWidth, buttonHeight);

			UI.DrawRoundedPanel(bottomLeft + new Vector2(0.15f, -0.2f), size, new Color(0, 0, 0, 0.35f), Anchor.BottomLeft);
			UI.DrawRoundedPanel(bottomLeft - Vector2.one * 0.07f, size + Vector2.one * 0.14f, SandwiredUI.Accent, Anchor.BottomLeft);
			UI.DrawRoundedPanel(bottomLeft, size, theme.buttonCols.hover, Anchor.BottomLeft);
			Bounds2D bounds = UI.PrevBounds;
			string text = dragIsCollection ? dragLabel : dragName;
			UI.DrawText(text, theme.font, theme.fontSize, bounds.Centre + Vector2.right * (dragIsCollection ? -0.2f : 0), Anchor.TextFirstLineCentre, theme.textCols.hover);

			if (popupShown) PaintPopupLine();

			// Over a collection: where it goes.
			if (chipDragDropTarget != null)
			{
				DesktopTheme.Text("\u2192 " + chipDragDropTarget.Name, bounds.CentreTop + Vector2.up * 0.75f, 0.42f, SandwiredUI.Gold, Anchor.TextCentre, true);
			}
		}

		static void ClearChipCategoryDrag()
		{
			dragName = null;
			dragLabel = null;
			dragActive = false;
			dragPlacing = false;
			dragFromPopup = false;
			dragIsCollection = false;
			chipDragDropTarget = null;
			barSlot = -1;
			popupGap = -1;
			popupLineY = float.NaN;
		}

		public static bool IsDragging => dragActive;

		public static bool MouseIsOverBar() => InputHelper.MouseInBounds_ScreenSpace(barBounds_ScreenSpace);

		public static void ExitToMainMenu()
		{
			if (Project.ActiveProject.ActiveChipHasUnsavedChanges()) UnsavedChangesPopup.OpenPopup(ExitIfTrue);
			else ExitIfTrue(true);

			static void ExitIfTrue(bool exit)
			{
				if (exit)
				{
					Project.ActiveProject.NotifyExit();
					UIDrawer.SetActiveMenu(UIDrawer.MenuType.MainMenu);
				}
			}
		}

		static void OpenSaveMenu() => UIDrawer.SetActiveMenu(UIDrawer.MenuType.ChipSave);
		static void OpenSearchMenu() => UIDrawer.SetActiveMenu(UIDrawer.MenuType.Search);
		static void OpenLibraryMenu() => UIDrawer.SetActiveMenu(UIDrawer.MenuType.ChipLibrary);
		static void OpenPreferencesMenu() => UIDrawer.SetActiveMenu(UIDrawer.MenuType.Preferences);
		static void OpenDiagnosticsMenu() => UIDrawer.SetActiveMenu(UIDrawer.MenuType.SimulationDiagnostics);

		public static void CreateNewChip()
		{
			if (Project.ActiveProject.ActiveChipHasUnsavedChanges()) UnsavedChangesPopup.OpenPopup(ConfirmNewChip);
			else ConfirmNewChip(true);

			static void ConfirmNewChip(bool confirm)
			{
				if (confirm)
				{
					Project.ActiveProject.CreateBlankDevChip();
				}
			}
		}

		static void HandleKeyboardShortcuts()
		{
			if (MenuButtonsAndShortcutsEnabled)
			{
				if (KeyboardShortcuts.CreateNewChipShortcutTriggered) CreateNewChip();
				if (KeyboardShortcuts.SaveShortcutTriggered) OpenSaveMenu();
				if (KeyboardShortcuts.LibraryShortcutTriggered) OpenLibraryMenu();
			}

			if (KeyboardShortcuts.PreferencesShortcutTriggered) OpenPreferencesMenu();
			if (KeyboardShortcuts.QuitToMainMenuShortcutTriggered) ExitToMainMenu();
		}

		public static void Reset()
		{
			scrollX = 0;
			chipBarTotalWidthLastFrame = 0;
			isDraggingChipBar = false;
			activeCollection = null;
			popupRevealFor = null;
			slidX.Clear();
			buttonWidths.Clear();
			panelSlot = -1;
			panelDropTarget = null;
			ClearChipCategoryDrag();
		}
	}
}
