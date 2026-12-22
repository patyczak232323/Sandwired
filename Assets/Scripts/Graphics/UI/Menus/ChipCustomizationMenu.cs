using System;
using System.Collections.Generic;
using System.Linq;
using DLS.Description;
using DLS.Game;
using DLS.Simulation;
using Seb.Helpers;
using Seb.Types;
using Seb.Vis;
using Seb.Vis.UI;
using UnityEngine;

namespace DLS.Graphics
{
	public static class ChipCustomizationMenu
	{
		static readonly string[] nameDisplayOptions =
		{
			"MIDDLE",
			"TOP",
			"HIDDEN"
		};

		static readonly string[] cacheModeOptions = { "AUTO", "NORMAL", "FULL" };


		// ---- State ----
		static SubChipInstance[] subChipsWithDisplays;
		static string displayLabelString;
		static string colHexCodeString;
		static ChipCacheAnalysis cacheAnalysis;
		static PersistentCacheInfo persistentCacheInfo;
		static int nestedCacheableCount;

		static readonly UIHandle ID_DisplaysScrollView = new("CustomizeMenu_DisplaysScroll");
		static readonly UIHandle ID_ColourPicker = new("CustomizeMenu_ChipCol");
		static readonly UIHandle ID_ColourHexInput = new("CustomizeMenu_ChipColHexInput");
		static readonly UIHandle ID_NameDisplayOptions = new("CustomizeMenu_NameDisplayOptions");
		static readonly UIHandle ID_CacheMode = new("CustomizeMenu_CacheMode");
		static readonly UI.ScrollViewDrawElementFunc drawDisplayScrollEntry = DrawDisplayScroll;
		static readonly Func<string, bool> hexStringInputValidator = ValidateHexStringInput;

		public static void OnMenuOpened()
		{
			DevChipInstance chip = Project.ActiveProject.ViewedChip;
			subChipsWithDisplays = chip.GetSubchips().Where(c => c.Description.HasDisplay()).OrderBy(c => c.Position.x).ThenBy(c => c.Position.y).ToArray();
			CustomizationSceneDrawer.OnCustomizationMenuOpened();
			displayLabelString = $"DISPLAYS ({subChipsWithDisplays.Length}):";

			cacheAnalysis = CombinationalChipCacheManager.Analyze(
				ChipSaveMenu.ActiveCustomizeDescription,
				Project.ActiveProject.chipLibrary);
			persistentCacheInfo = CombinationalChipCacheManager.GetPersistentCacheInfo(
				ChipSaveMenu.ActiveCustomizeDescription,
				Project.ActiveProject.chipLibrary);
			nestedCacheableCount = CombinationalChipCacheManager.CountCacheableNestedDescriptions(
				ChipSaveMenu.ActiveCustomizeDescription,
				Project.ActiveProject.chipLibrary);
			InitUIFromChipDescription();
		}

		const float RightPanelContentWidth = 31f;
		const float EdgePad = 1.1f;
		const float SectionGap = 0.75f;
		const float SubHeaderHeight = 2.55f;
		const float AppearanceBodyHeight = 17.4f;

		static bool Upright => MobileUI.IsActive && MobileUI.Portrait;

		// On a phone the panels reach the edge of the screen, beside a camera cut-out too.
		public static float LeftPanelWidth => 24f + (MobileUI.IsActive ? MobileUI.SafeRectUI.xMin : 0);
		static float RightPanelWidth => RightPanelContentWidth + (MobileUI.IsActive ? MobileUI.UIWidth - MobileUI.SafeRectUI.xMax : 0);

		// Tall enough for a finger on a phone.
		static float ControlHeight => MobileUI.IsActive ? 3.4f : DrawSettings.ButtonHeight;

		// Upright, the options are in one panel under the chip's preview.
		const float UprightCacheHeight = 7.6f;
		static float UprightPanelTop => MobileUI.SafeRectUI.yMin + EdgePad + MenuHelper.PopupButtonHeight + EdgePad +
			UprightCacheHeight + SubHeaderHeight + SectionGap +
			AppearanceBodyHeight + SubHeaderHeight + SectionGap +
			ControlHeight + 1.85f + 1.6f;

		// The part of the screen the panels leave free for the chip's preview, in UI units.
		static Rect PreviewRectUI
		{
			get
			{
				if (!MobileUI.IsActive) return Rect.MinMaxRect(LeftPanelWidth, 0, UI.DefaultWidth - RightPanelWidth, UI.DefaultWidth * 9 / 16f);
				Rect safe = MobileUI.SafeRectUI;
				if (Upright) return Rect.MinMaxRect(0, UprightPanelTop, MobileUI.UIWidth, safe.yMax - MobileUI.ScreenHeaderHeight);
				return Rect.MinMaxRect(LeftPanelWidth, safe.yMin, MobileUI.UIWidth - RightPanelWidth, safe.yMax);
			}
		}

		public static Rect PreviewRectPixels => MobileUI.IsActive
			? DesktopLayout.Scaled(PreviewRectUI, Screen.width / Mathf.Max(1f, MobileUI.UIWidth))
			: DesktopLayout.CanvasToPixels(PreviewRectUI);

		// Whether the mouse or finger is where the chip can be seen, and not on a panel over it.
		// While a display is being placed only the phone's header is shown.
		public static bool PointerOverPreview
		{
			get
			{
				if (!CustomizationSceneDrawer.IsPlacingDisplay) return PreviewRectPixels.Contains(InputHelper.MousePos);
				if (!MobileUI.IsActive) return true;
				Vector2 point = InputHelper.MousePos * (MobileUI.UIWidth / Mathf.Max(1f, Screen.width));
				return point.y < MobileUI.SafeRectUI.yMax - MobileUI.ScreenHeaderHeight || point.x > MobileUI.CustomizeHeaderWidth;
			}
		}

		public static void DrawMenu()
		{
			// Don't draw menu when placing display
			if (CustomizationSceneDrawer.IsPlacingDisplay) return;

			int cancelConfirmButtonIndex = Upright ? DrawUprightLayout() : DrawSideLayout();

			// Cancel (also Escape, and BACK on a phone, which used to do nothing here)
			if (cancelConfirmButtonIndex == 0 || (KeyboardShortcuts.CancelShortcutTriggered && !CustomizationSceneDrawer.DisplayBusyThisFrame))
			{
				RevertChanges();
				UIDrawer.SetActiveMenu(UIDrawer.MenuType.ChipSave);
			}
			// Confirm
			else if (cancelConfirmButtonIndex == 1)
			{
				UpdateCustomizeDescription();
				UIDrawer.SetActiveMenu(UIDrawer.MenuType.ChipSave);
			}
		}

		static readonly Color DividerCol = ColHelper.MakeCol255(58);

		// Two sidebars leave the centre of the screen exclusively for the live chip
		// preview/customization scene.
		static int DrawSideLayout()
		{
			DrawSettings.UIThemeDLS theme = DrawSettings.ActiveUITheme;
			bool mobile = MobileUI.IsActive;
			float leftPanelWidth = LeftPanelWidth;
			float rightPanelWidth = RightPanelWidth;
			const float headerHeight = 3.1f;

			UI.DrawPanel(UI.TopLeft, new Vector2(leftPanelWidth, UI.Height), theme.MenuPanelCol, Anchor.TopLeft);
			UI.DrawPanel(UI.TopRight, new Vector2(rightPanelWidth, UI.Height), theme.MenuPanelCol, Anchor.TopRight);
			UI.DrawLine(new Vector2(leftPanelWidth, 0), new Vector2(leftPanelWidth, UI.Height), 0.08f, DividerCol);
			UI.DrawLine(new Vector2(UI.Width - rightPanelWidth, 0), new Vector2(UI.Width - rightPanelWidth, UI.Height), 0.08f, DividerCol);

			// ---------------- Left: chip properties ----------------
			float leftX = EdgePad + (mobile ? MobileUI.SafeRectUI.xMin : 0);
			float bottom = EdgePad + (mobile ? MobileUI.SafeRectUI.yMin : 0);
			float leftContentWidth = leftPanelWidth - leftX - EdgePad;
			float leftY;
			if (mobile)
			{
				// On a phone the header with BACK and the title covers the top of this panel.
				leftY = MobileUI.SafeRectUI.yMax - MobileUI.ScreenHeaderHeight - 1.6f;
			}
			else
			{
				Vector2 leftTop = new(leftX, UI.Height - EdgePad);
				DrawSectionHeader("CUSTOMIZE CHIP", leftTop, leftContentWidth, headerHeight, theme, true);
				leftY = leftTop.y - headerHeight - 1.35f;
			}

			leftY = DrawNameDisplayOption(new Vector2(leftX, leftY), leftContentWidth) - (mobile ? 1.6f : 2.1f);
			leftY = DrawCacheModeOption(new Vector2(leftX, leftY), leftContentWidth) - (mobile ? SectionGap : 1.2f);

			// Actions stay pinned to the bottom instead of shifting with content.
			float buttonHeight = MenuHelper.PopupButtonHeight;
			int cancelConfirmButtonIndex = MenuHelper.DrawButtonPair("CANCEL", "CONFIRM", new Vector2(leftX, bottom + buttonHeight), leftContentWidth, false, height: buttonHeight);

			// ---------------- Right: unified inspector ----------------
			float rightX = UI.Width - rightPanelWidth + EdgePad;
			const float rightContentWidth = RightPanelContentWidth - EdgePad * 2;
			float rightY = (mobile ? MobileUI.SafeRectUI.yMax : UI.Height) - EdgePad;

			if (mobile)
			{
				// A phone held sideways is not tall enough for all the sections on the right.
				float cacheBottom = bottom + buttonHeight + SectionGap;
				float cacheHeight = leftY - SubHeaderHeight - cacheBottom;
				if (cacheHeight > 4f)
				{
					DrawSectionHeader("CACHE INFO", new Vector2(leftX, leftY), leftContentWidth, SubHeaderHeight, theme, false);
					DrawCacheInfoPanel(theme, new Vector2(leftX, leftY - SubHeaderHeight), leftContentWidth, cacheHeight);
				}
			}
			else
			{
				Color hintCol = new(1, 1, 1, 0.55f);
				UI.DrawText("Controls simulation cache", theme.FontRegular, theme.FontSizeRegular * 0.64f, new Vector2(leftX, leftY), Anchor.TextCentreLeft, hintCol);
				leftY -= 1.45f;
				UI.DrawText("behaviour for this chip.", theme.FontRegular, theme.FontSizeRegular * 0.64f, new Vector2(leftX, leftY), Anchor.TextCentreLeft, hintCol);

				DrawSectionHeader("CHIP INSPECTOR", new Vector2(rightX, rightY), rightContentWidth, headerHeight, theme, true);
				rightY -= headerHeight + SectionGap;

				DrawSectionHeader("CACHE INFO", new Vector2(rightX, rightY), rightContentWidth, SubHeaderHeight, theme, false);
				rightY -= SubHeaderHeight;
				const float cacheBodyHeight = 13.7f;
				DrawCacheInfoPanel(theme, new Vector2(rightX, rightY), rightContentWidth, cacheBodyHeight);
				rightY -= cacheBodyHeight + SectionGap;
			}

			DrawSectionHeader("APPEARANCE", new Vector2(rightX, rightY), rightContentWidth, SubHeaderHeight, theme, false);
			rightY -= SubHeaderHeight;
			DrawAppearancePanel(theme, new Vector2(rightX, rightY), rightContentWidth, AppearanceBodyHeight);
			rightY -= AppearanceBodyHeight + SectionGap;

			DrawSectionHeader($"DISPLAYS ({subChipsWithDisplays.Length})", new Vector2(rightX, rightY), rightContentWidth, SubHeaderHeight, theme, false);
			rightY -= SubHeaderHeight;

			DrawDisplaysPanel(theme, new Vector2(rightX, rightY), rightContentWidth, Mathf.Max(4f, rightY - bottom));
			return cancelConfirmButtonIndex;
		}

		// A phone held upright: the preview on top, everything else under it.
		static int DrawUprightLayout()
		{
			DrawSettings.UIThemeDLS theme = DrawSettings.ActiveUITheme;
			Rect safe = MobileUI.SafeRectUI;
			float x = safe.xMin + EdgePad;
			float width = safe.width - EdgePad * 2;
			float top = UprightPanelTop;

			UI.DrawPanel(new Vector2(0, top), new Vector2(UI.Width, top), theme.MenuPanelCol, Anchor.TopLeft);
			UI.DrawLine(new Vector2(0, top), new Vector2(UI.Width, top), 0.08f, DividerCol);

			float y = top - 1.6f;
			float optionWidth = (width - EdgePad) / 2;
			DrawNameDisplayOption(new Vector2(x, y), optionWidth);
			y = DrawCacheModeOption(new Vector2(x + optionWidth + EdgePad, y), optionWidth) - SectionGap;

			const float appearanceWidth = RightPanelContentWidth - EdgePad * 2;
			float displaysX = x + appearanceWidth + EdgePad;
			float displaysWidth = width - appearanceWidth - EdgePad;
			DrawSectionHeader("APPEARANCE", new Vector2(x, y), appearanceWidth, SubHeaderHeight, theme, false);
			DrawSectionHeader($"DISPLAYS ({subChipsWithDisplays.Length})", new Vector2(displaysX, y), displaysWidth, SubHeaderHeight, theme, false);
			y -= SubHeaderHeight;
			DrawAppearancePanel(theme, new Vector2(x, y), appearanceWidth, AppearanceBodyHeight);
			DrawDisplaysPanel(theme, new Vector2(displaysX, y), displaysWidth, AppearanceBodyHeight);
			y -= AppearanceBodyHeight + SectionGap;

			DrawSectionHeader("CACHE INFO", new Vector2(x, y), width, SubHeaderHeight, theme, false);
			y -= SubHeaderHeight;
			DrawCacheInfoPanel(theme, new Vector2(x, y), width, UprightCacheHeight);
			y -= UprightCacheHeight + EdgePad;

			return MenuHelper.DrawButtonPair("CANCEL", "CONFIRM", new Vector2(x, y), width, false, height: MenuHelper.PopupButtonHeight);
		}

		// Both return the bottom of what they drew.
		static float DrawNameDisplayOption(Vector2 pos, float width)
		{
			int mode = DrawOption("NAME DISPLAY", ID_NameDisplayOptions, nameDisplayOptions, ref pos, width);
			ChipSaveMenu.ActiveCustomizeDescription.NameLocation = (NameDisplayLocation)mode;
			return pos.y;
		}

		static float DrawCacheModeOption(Vector2 pos, float width)
		{
			int mode = DrawOption("SIM CACHE", ID_CacheMode, cacheModeOptions, ref pos, width);
			ChipSaveMenu.ActiveCustomizeDescription.CacheMode = (ChipCacheMode)mode;
			return pos.y;
		}

		static int DrawOption(string label, UIHandle id, string[] options, ref Vector2 pos, float width)
		{
			DrawSettings.UIThemeDLS theme = DrawSettings.ActiveUITheme;
			DrawFieldLabel(label, pos, theme);
			pos.y -= 1.85f;
			int index = UI.WheelSelector(id, options, pos, new Vector2(width, ControlHeight), GetCustomizationWheelTheme(theme), Anchor.TopLeft);
			pos.y -= ControlHeight;
			return index;
		}

		static WheelSelectorTheme GetCustomizationWheelTheme(DrawSettings.UIThemeDLS theme)
		{
			WheelSelectorTheme wheelTheme = theme.OptionsWheel;
			wheelTheme.buttonTheme = theme.MainMenuButtonTheme;
			wheelTheme.buttonTheme.font = theme.FontBold;
			wheelTheme.buttonTheme.fontSize = theme.FontSizeRegular;
			wheelTheme.backgroundCol = ColHelper.Darken(theme.MenuPanelCol, 0.08f);
			wheelTheme.textCol = Color.white;
			wheelTheme.inactiveTextCol = ColHelper.MakeCol255(125);
			return wheelTheme;
		}

		static void DrawSectionHeader(string text, Vector2 topLeft, float width, float height, DrawSettings.UIThemeDLS theme, bool major)
		{
			SandwiredUI.DrawSectionHeader(text, topLeft, width, height, major);
		}

		static void DrawFieldLabel(string text, Vector2 pos, DrawSettings.UIThemeDLS theme)
		{
			UI.DrawText(
				text,
				theme.FontBold,
				theme.FontSizeRegular * 0.72f,
				pos,
				Anchor.TextCentreLeft,
				new Color(1, 1, 1, 0.78f));
		}

		static void DrawAppearancePanel(DrawSettings.UIThemeDLS theme, Vector2 topLeft, float width, float height)
		{
			Color bodyCol = ColHelper.Darken(theme.MenuPanelCol, 0.065f);
			UI.DrawPanel(topLeft, new Vector2(width, height), bodyCol, Anchor.TopLeft);

			const float innerPad = 0.9f;
			const float pickerWidth = 12.8f;
			Vector2 pickerTopLeft = topLeft + new Vector2(innerPad, -innerPad - 1.45f);
			UI.DrawText(
				"CHIP COLOR",
				theme.FontBold,
				theme.FontSizeRegular * 0.68f,
				topLeft + new Vector2(innerPad, -0.8f),
				Anchor.TextCentreLeft,
				new Color(1, 1, 1, 0.78f));

			Color newCol = UI.DrawColourPicker(ID_ColourPicker, pickerTopLeft, pickerWidth, Anchor.TopLeft);

			float detailsX = topLeft.x + innerPad + pickerWidth + 1.25f;
			float detailsWidth = width - (detailsX - topLeft.x) - innerPad;
			Vector2 detailsTop = new(detailsX, topLeft.y - 1.25f);

			UI.DrawText(
				"PREVIEW",
				theme.FontBold,
				theme.FontSizeRegular * 0.62f,
				detailsTop,
				Anchor.TextCentreLeft,
				new Color(1, 1, 1, 0.72f));

			Vector2 previewTopLeft = detailsTop + Vector2.down * 1.25f;
			float previewHeight = 4.4f;
			UI.DrawPanel(previewTopLeft, new Vector2(detailsWidth, previewHeight), ChipSaveMenu.ActiveCustomizeDescription.Colour, Anchor.TopLeft);
			Bounds2D previewBounds = UI.PrevBounds;
			UI.DrawLine(previewBounds.BottomLeft, previewBounds.TopLeft, 0.05f, ColHelper.MakeCol255(100));
			UI.DrawLine(previewBounds.TopLeft, previewBounds.TopRight, 0.05f, ColHelper.MakeCol255(100));
			UI.DrawLine(previewBounds.TopRight, previewBounds.BottomRight, 0.05f, ColHelper.MakeCol255(100));
			UI.DrawLine(previewBounds.BottomRight, previewBounds.BottomLeft, 0.05f, ColHelper.MakeCol255(100));

			Vector2 hexLabelPos = previewTopLeft + Vector2.down * (previewHeight + 1.25f);
			UI.DrawText(
				"HEX VALUE",
				theme.FontBold,
				theme.FontSizeRegular * 0.62f,
				hexLabelPos,
				Anchor.TextCentreLeft,
				new Color(1, 1, 1, 0.72f));

			InputFieldTheme inputTheme = theme.ChipNameInputField;
			inputTheme.fontSize = theme.FontSizeRegular * 0.8f;
			InputFieldState hexColInput = UI.InputField(
				ID_ColourHexInput,
				inputTheme,
				hexLabelPos + Vector2.down * 1.1f,
				new Vector2(detailsWidth, DrawSettings.ButtonHeight),
				"#",
				Anchor.TopLeft,
				0.65f,
				hexStringInputValidator);

			if (newCol != ChipSaveMenu.ActiveCustomizeDescription.Colour)
			{
				ChipSaveMenu.ActiveCustomizeDescription.Colour = newCol;
				UpdateChipColHexStringFromColour(newCol);
			}
			else if (colHexCodeString != hexColInput.text)
			{
				UpdateChipColFromHexString(hexColInput.text);
			}
		}

		static void DrawDisplaysPanel(DrawSettings.UIThemeDLS theme, Vector2 topLeft, float width, float height)
		{
			if (subChipsWithDisplays.Length == 0)
			{
				Color emptyCol = ColHelper.Darken(theme.MenuPanelCol, 0.065f);
				UI.DrawPanel(topLeft, new Vector2(width, height), emptyCol, Anchor.TopLeft);
				Bounds2D bounds = UI.PrevBounds;
				UI.DrawText(
					"No displays available.",
					theme.FontRegular,
					theme.FontSizeRegular * 0.65f,
					bounds.Centre,
					Anchor.Centre,
					new Color(1, 1, 1, 0.45f));
				return;
			}

			UI.DrawScrollView(
				ID_DisplaysScrollView,
				topLeft,
				new Vector2(width, height),
				UILayoutHelper.DefaultSpacing,
				Anchor.TopLeft,
				theme.ScrollTheme,
				drawDisplayScrollEntry,
				subChipsWithDisplays.Length);
		}

		static void DrawDisplayScroll(Vector2 pos, float width, int i, bool isLayoutPass)
		{
			DrawSettings.UIThemeDLS theme = DrawSettings.ActiveUITheme;

			SubChipInstance subChip = subChipsWithDisplays[i];
			ChipDescription chipDesc = subChip.Description;
			string label = subChip.Label;
			string displayName = string.IsNullOrWhiteSpace(label) ? chipDesc.Name : label;

			bool enabled = CustomizationSceneDrawer.SelectedDisplay == null || subChip.ID != CustomizationSceneDrawer.SelectedDisplay.Desc.SubChipID; // display is removed from list when selected, so check manually here

			// A display can be on the chip once: choosing it again takes it off (the only way to do
			// that without a keyboard).
			DisplayInstance placed = ChipSaveMenu.ActiveCustomizeChip.Displays.Find(d => d.Desc.SubChipID == subChip.ID);
			string buttonText = placed == null ? displayName : "Remove: " + displayName;
			bool fitHeight = !MobileUI.IsActive;

			if (UI.Button(buttonText, theme.ButtonTheme, pos, new Vector2(width, fitHeight ? 0 : ControlHeight), enabled, false, fitHeight, Anchor.TopLeft))
			{
				if (placed != null)
				{
					ChipSaveMenu.ActiveCustomizeChip.Displays.Remove(placed);
					return;
				}

				// Display selected, start placement
				SubChipDescription subChipDesc = new(chipDesc.Name, subChipsWithDisplays[i].ID, string.Empty, Vector2.zero, null);
				SubChipInstance instance = new(chipDesc, subChipDesc);
				CustomizationSceneDrawer.StartPlacingDisplay(instance);
			}
		}

		static void RevertChanges()
		{
			ChipSaveMenu.RevertCustomizationStateToBeforeEnteringCustomizeMenu();
			InitUIFromChipDescription();
		}

		static void InitUIFromChipDescription()
		{
			// Init col picker to chip colour
			ColourPickerState chipColourPickerState = UI.GetColourPickerState(ID_ColourPicker);
			Color.RGBToHSV(ChipSaveMenu.ActiveCustomizeDescription.Colour, out chipColourPickerState.hue, out chipColourPickerState.sat, out chipColourPickerState.val);
			UpdateChipColHexStringFromColour(chipColourPickerState.GetRGB());

			// Init name display mode
			WheelSelectorState nameDisplayWheelState = UI.GetWheelSelectorState(ID_NameDisplayOptions);
			nameDisplayWheelState.index = (int)ChipSaveMenu.ActiveCustomizeDescription.NameLocation;
			UI.GetWheelSelectorState(ID_CacheMode).index = (int)ChipSaveMenu.ActiveCustomizeDescription.CacheMode;
		}


		static void DrawCacheInfoPanel(DrawSettings.UIThemeDLS theme, Vector2 topLeft, float width, float height)
		{
			Color bodyCol = ColHelper.Darken(theme.MenuPanelCol, 0.065f);
			UI.DrawPanel(topLeft, new Vector2(width, height), bodyCol, Anchor.TopLeft);

			const float padX = 0.9f;
			const float rowStep = 1.58f;
			// Characters of the small text that fit across the panel (38 in the desktop's).
			int maxChars = Mathf.FloorToInt(38 * width / (RightPanelContentWidth - EdgePad * 2));
			Vector2 pos = topLeft + new Vector2(padX, -1.15f);
			Color secondaryCol = new(1, 1, 1, 0.68f);

			DrawInfoLine(GetCacheHeadline(), true, 0.68f, Color.white);

			SplitPanelText(GetCacheReason(), maxChars, out string reasonA, out string reasonB);
			DrawInfoLine(reasonA, false, 0.52f, secondaryCol);
			if (!string.IsNullOrWhiteSpace(reasonB)) DrawInfoLine(reasonB, false, 0.52f, secondaryCol);

			SplitPanelText(GetCacheRamLine(), maxChars, out string ramA, out string ramB);
			DrawInfoLine(ramA, false, 0.56f, Color.white);
			if (!string.IsNullOrWhiteSpace(ramB)) DrawInfoLine(ramB, false, 0.56f, secondaryCol);

			SplitPanelText(GetCacheDiskLine(), maxChars, out string diskA, out string diskB);
			DrawInfoLine(diskA, false, 0.56f, Color.white);
			if (!string.IsNullOrWhiteSpace(diskB)) DrawInfoLine(diskB, false, 0.56f, secondaryCol);

			void DrawInfoLine(string text, bool bold, float scale, Color col)
			{
				if (string.IsNullOrWhiteSpace(text) || pos.y < topLeft.y - height + 0.6f) return;
				UI.DrawText(
					text,
					bold ? theme.FontBold : theme.FontRegular,
					theme.FontSizeRegular * scale,
					pos,
					Anchor.TextCentreLeft,
					col);
				pos += Vector2.down * rowStep;
			}
		}

		static string GetCacheHeadline()
		{
			ChipCacheMode mode = ChipSaveMenu.ActiveCustomizeDescription.CacheMode;
			if (mode == ChipCacheMode.Normal) return "SIM CACHE: OFF";

			if (cacheAnalysis.CanCache &&
			    CombinationalChipCacheManager.CanBuildFullCache(
				    ChipSaveMenu.ActiveCustomizeDescription,
				    cacheAnalysis,
				    out _))
			{
				return $"FULL LUT: ENABLED ({cacheAnalysis.InputBitCount} bits)";
			}

			if (nestedCacheableCount > 0) return $"CACHE: HYBRID ({nestedCacheableCount} LUT)";
			return "CACHE: STATEFUL / LIVE";
		}

		static string GetCacheReason()
		{
			ChipCacheMode mode = ChipSaveMenu.ActiveCustomizeDescription.CacheMode;
			string text;

			if (mode == ChipCacheMode.Normal)
			{
				text = "Reason: disabled by user";
			}
			else if (!cacheAnalysis.CanCache)
			{
				text = nestedCacheableCount > 0
					? "Root stays live (state/feedback); safe nested combinational chips use LUTs"
					: "State/feedback logic stays live; an input-only LUT would be incorrect";
			}
			else if (!CombinationalChipCacheManager.CanBuildFullCache(
				         ChipSaveMenu.ActiveCustomizeDescription,
				         cacheAnalysis,
				         out string reason))
			{
				text = "Reason: " + reason;
			}
			else
			{
				text = "Mode: full binary LUT; build/load runs in background";
			}

			return text;
		}

		static string GetCacheRamLine()
		{
			ChipCacheMode mode = ChipSaveMenu.ActiveCustomizeDescription.CacheMode;
			if (mode == ChipCacheMode.Normal) return "RAM: disabled";

			if (!cacheAnalysis.CanCache ||
			    !CombinationalChipCacheManager.CanBuildFullCache(
				    ChipSaveMenu.ActiveCustomizeDescription,
				    cacheAnalysis,
				    out _))
			{
				return nestedCacheableCount > 0
					? $"RAM: {nestedCacheableCount} nested LUT(s), background"
					: "RAM: normal live simulation";
			}

			ChipDescription saved = Project.ActiveProject.ViewedChip.LastSavedDescription;
			if (saved != null &&
			    CombinationalChipCacheManager.TryGetStats(saved, out int entries, out int target) &&
			    CombinationalChipCacheManager.TryGetBuildInfo(
				    saved,
				    out bool ready,
				    out double buildMs,
				    out long bytes,
				    out string failure))
			{
				if (!string.IsNullOrWhiteSpace(failure)) return "RAM: build failed";
				if (ready)
				{
					string timing = buildMs > 0.01 ? $" | build {buildMs:0.0} ms" : string.Empty;
					return $"RAM: {entries:N0}/{target:N0} | {CombinationalChipCacheManager.FormatBytes(bytes)}{timing}";
				}

				if (target > 0)
				{
					if (CombinationalChipCacheManager.TryGetRuntimePersistenceInfo(
						    saved,
						    out _,
						    out _,
						    out string runtimeStatus) &&
					    runtimeStatus == "QUEUED")
					{
						return $"RAM: queued {entries:N0}/{target:N0} (background)";
					}

					return $"RAM: building {entries:N0}/{target:N0} (background)";
				}
			}

			long estimated = CombinationalChipCacheManager.GetEstimatedMemoryBytes(
				ChipSaveMenu.ActiveCustomizeDescription,
				cacheAnalysis);
			return $"RAM: queued | ~{CombinationalChipCacheManager.FormatBytes(estimated)}";
		}

		static string GetCacheDiskLine()
		{
			if (!cacheAnalysis.CanCache ||
			    !CombinationalChipCacheManager.CanBuildFullCache(
				    ChipSaveMenu.ActiveCustomizeDescription,
				    cacheAnalysis,
				    out _))
			{
				return nestedCacheableCount > 0 ? "DISK: nested LUTs persisted separately" : "DISK: root LUT not applicable";
			}

			ChipDescription saved = Project.ActiveProject.ViewedChip.LastSavedDescription;
			if (saved != null &&
			    CombinationalChipCacheManager.TryGetRuntimePersistenceInfo(
				    saved,
				    out bool loadedFromDisk,
				    out double loadMs,
				    out string diskMessage))
			{
				if (loadedFromDisk) return $"DISK: loaded in {loadMs:0.0} ms";
				if (diskMessage == "DISK VALID") return "DISK: VALID";
				if (!string.IsNullOrWhiteSpace(diskMessage) &&
				    (diskMessage.Contains("BACKGROUND") || diskMessage == "QUEUED" || diskMessage.StartsWith("LOADING") || diskMessage.StartsWith("SAVING")))
				{
					return "DISK: " + diskMessage;
				}
			}

			if (!persistentCacheInfo.Supported)
			{
				return "DISK: " + persistentCacheInfo.Status;
			}

			string size = persistentCacheInfo.FileBytes > 0
				? " | " + CombinationalChipCacheManager.FormatBytes(persistentCacheInfo.FileBytes)
				: string.Empty;
			return "DISK: " + persistentCacheInfo.Status + size;
		}

		static void SplitPanelText(string text, int maxChars, out string first, out string second)
		{
			first = Language.Translate(text ?? string.Empty);
			second = string.Empty;
			if (first.Length <= maxChars) return;

			int split = first.LastIndexOf(' ', Math.Min(maxChars, first.Length - 1));
			if (split <= 0) split = maxChars;

			second = first.Substring(split).TrimStart();
			first = first.Substring(0, split).TrimEnd();

			if (second.Length > maxChars)
			{
				second = second.Substring(0, Math.Max(0, maxChars - 3)) + "...";
			}
		}

		static void UpdateCustomizeDescription()
		{
			List<DisplayInstance> displays = ChipSaveMenu.ActiveCustomizeChip.Displays;
			ChipSaveMenu.ActiveCustomizeDescription.Displays = displays.Select(s => s.Desc).ToArray();
		}

		static void UpdateChipColHexStringFromColour(Color col)
		{
			int colInt = (byte)(col.r * 255) << 16 | (byte)(col.g * 255) << 8 | (byte)(col.b * 255);
			colHexCodeString = "#" + $"{colInt:X6}";
			UI.GetInputFieldState(ID_ColourHexInput).SetText(colHexCodeString, false);
		}

		static void UpdateChipColFromHexString(string hexString)
		{
			colHexCodeString = hexString;
			hexString = hexString.Replace("#", "");
			hexString = hexString.PadRight(6, '0');

			if (ColHelper.TryParseHexCode(hexString, out Color col))
			{
				UI.GetColourPickerState(ID_ColourPicker).SetRGB(col);
				ChipSaveMenu.ActiveCustomizeDescription.Colour = col;
			}
		}

		static bool ValidateHexStringInput(string text)
		{
			if (string.IsNullOrWhiteSpace(text)) return true;

			int numHexDigits = 0;

			for (int i = 0; i < text.Length; i++)
			{
				if (i == 0 && text[i] == '#') continue;

				if (Uri.IsHexDigit(text[i]))
				{
					numHexDigits++;
				}
				else return false;
			}

			return numHexDigits <= 6;
		}
	}
}