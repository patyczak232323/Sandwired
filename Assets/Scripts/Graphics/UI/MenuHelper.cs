using System;
using DLS.Game;
using Seb.Helpers;
using Seb.Types;
using Seb.Vis;
using Seb.Vis.UI;
using UnityEngine;
using static DLS.Graphics.DrawSettings;

namespace DLS.Graphics
{
	public static class MenuHelper
	{
		public enum CancelConfirmResult
		{
			None,
			Cancel,
			Confirm
		}

		static readonly string[] ButtonGroupNames = { "A", "B", "C" };
		static readonly bool[] ButtonGroupInteractableStates = { true, true, true };

		public static UIThemeDLS Theme => ActiveUITheme;

		// Buttons a finger can hit on a phone.
		public static float PopupButtonHeight => MobileUI.IsActive ? 4.4f : ButtonHeight;

		// Where a small popup centres itself. On a phone it sits near the top of the screen,
		// so the on-screen keyboard never covers its text field or buttons.
		public static Vector2 PopupCentre(float offsetUp)
		{
			if (!MobileUI.IsActive) return UI.Centre + Vector2.up * offsetUp;
			Rect safe = MobileUI.SafeRectUI;
			return new Vector2(safe.center.x, Mathf.Min(UI.Centre.y + offsetUp, safe.yMax - 13f));
		}

		public static Vector2 DrawLabelSectionOfLabelInputPair(Vector2 topLeft, Vector2 size, string label, Color labelCol, bool drawBackground)
		{
			const float pad = 1;
			if (drawBackground) UI.DrawPanel(topLeft, size, SandwiredUI.Surface, Anchor.TopLeft);
			Vector2 centreLeft = topLeft + Vector2.down * size.y / 2;
			UI.DrawText(label, Theme.FontRegular, Theme.FontSizeRegular, centreLeft + Vector2.right * pad, Anchor.TextCentreLeft, labelCol);
			Vector2 centreRight = centreLeft + Vector2.right * size.x;
			return centreRight;
		}

		public static int LabeledOptionsWheel(string label, Color labelCol, Vector2 topLeft, Vector2 size, UIHandle id, string[] wheelOptions, float wheelWidth, bool drawBackground = false)
		{
			Vector2 centreRight = DrawLabelSectionOfLabelInputPair(topLeft, size, label, labelCol, drawBackground);
			int wheelIndex = UI.WheelSelector(id, wheelOptions, centreRight, new Vector2(wheelWidth, size.y), Theme.OptionsWheel, Anchor.CentreRight);
			UI.OverridePreviousBounds(Bounds2D.CreateFromTopLeftAndSize(topLeft, size));
			return wheelIndex;
		}

		public static InputFieldState LabeledInputField(string label, Color labelCol, Vector2 topLeft, Vector2 size, UIHandle id, Func<string, bool> validation, float inputFieldWidth, bool drawBackground = false)
		{
			InputFieldTheme inputFieldTheme = Theme.ChipNameInputField;
			inputFieldTheme.fontSize = Theme.FontSizeRegular;

			Vector2 centreRight = DrawLabelSectionOfLabelInputPair(topLeft, size, label, labelCol, drawBackground);
			InputFieldState state = UI.InputField(id, inputFieldTheme, centreRight, new Vector2(inputFieldWidth, size.y), string.Empty, Anchor.CentreRight, 1, validation);
			UI.OverridePreviousBounds(Bounds2D.CreateFromTopLeftAndSize(topLeft, size));
			return state;
		}

		public static void DrawText(string text, Vector2 pos, Anchor anchor, Color col, bool bold = false)
		{
			FontType font = bold ? Theme.FontBold : Theme.FontRegular;
			UI.DrawText(text, font, Theme.FontSizeRegular, pos, anchor, col);
		}

		public static void DrawCentredTextWithBackground(string text, Vector2 pos, Vector2 size, Anchor anchor, Color col, Color bgCol, bool bold = false)
		{
			UI.DrawPanel(pos, size, bgCol, anchor);
			Bounds2D bgBounds = UI.PrevBounds;
			DrawText(text, bgBounds.Centre, Anchor.TextFirstLineCentre, col, bold);
			UI.OverridePreviousBounds(bgBounds);
		}

		public static void DrawLeftAlignTextWithBackground(string text, Vector2 pos, Vector2 size, Anchor anchor, Color col, Color bgCol, bool bold = false, float textPadX = 1)
		{
			UI.DrawPanel(pos, size, bgCol, anchor);
			Bounds2D bgBounds = UI.PrevBounds;
			DrawText(text, bgBounds.CentreLeft + Vector2.right * textPadX, Anchor.TextCentreLeft, col, bold);
			UI.OverridePreviousBounds(bgBounds);
		}

		public static void DrawBackgroundOverlay()
		{
			UI.DrawFullscreenPanel(Theme.MenuBackgroundOverlayCol);
		}

		public static void DrawReservedMenuPanel(Draw.ID panelID, Bounds2D contentBounds, bool pad = true)
		{
			if (pad) contentBounds = Bounds2D.Grow(contentBounds, PanelUIPadding);
			UI.ModifyPanel(panelID, contentBounds, SandwiredUI.SurfaceRaised);
			SandwiredUI.DrawFrame(contentBounds);
		}

		public static int DrawButtonPair(string nameA, string nameB, Vector2 topLeft, float width, bool addVerticalPadding, bool interactableA = true, bool interactableB = true, bool ignoreInputs = false, float height = ButtonHeight)
		{
			if (addVerticalPadding) topLeft += Vector2.down * (DefaultButtonSpacing * 3);

			ButtonGroupNames[0] = nameA;
			ButtonGroupNames[1] = nameB;
			ButtonGroupInteractableStates[0] = interactableA;
			ButtonGroupInteractableStates[1] = interactableB;

			int buttonIndex = UI.HorizontalButtonGroup(ButtonGroupNames.AsSpan(0, 2), ButtonGroupInteractableStates.AsSpan(0, 2), Theme.ButtonTheme, topLeft, new Vector2(width, height), DefaultButtonSpacing, 0, Anchor.TopLeft, ignoreInputs: ignoreInputs);
			return buttonIndex;
		}

		public static int DrawButtonTriplet(string nameA, string nameB, string nameC, Vector2 topLeft, float width, bool addVerticalPadding, bool interactableA = true, bool interactableB = true, bool interactableC = true, bool ignoreInputs = false)
		{
			if (addVerticalPadding) topLeft += Vector2.down * (DefaultButtonSpacing * 3);

			ButtonGroupNames[0] = nameA;
			ButtonGroupNames[1] = nameB;
			ButtonGroupNames[2] = nameC;
			ButtonGroupInteractableStates[0] = interactableA;
			ButtonGroupInteractableStates[1] = interactableB;
			ButtonGroupInteractableStates[2] = interactableC;

			int buttonIndex = UI.HorizontalButtonGroup(ButtonGroupNames.AsSpan(0, 3), ButtonGroupInteractableStates.AsSpan(0, 3), Theme.ButtonTheme, topLeft, new Vector2(width, ButtonHeight), DefaultButtonSpacing, 0, Anchor.TopLeft, ignoreInputs: ignoreInputs);
			return buttonIndex;
		}

		public static CancelConfirmResult DrawCancelConfirmButtons(Vector2 topLeft, float width, bool addVerticalPadding, bool useKeyboardShortcuts = true, bool canCancel = true, bool canConfirm = true, string confirmLabel = "SAVE", bool danger = false)
		{
			if (addVerticalPadding) topLeft += Vector2.down * (DefaultButtonSpacing * 3);
			const int CancelIndex = 0;
			const int ConfirmIndex = 1;

			const float gap = DefaultButtonSpacing;
			Vector2 size = new((width - gap) / 2, PopupButtonHeight);
			ButtonTheme confirmTheme = MobileTheme.WithFontScale(danger ? MobileTheme.Danger : MobileTheme.Primary, 1 / 0.86f);
			int buttonIndex = -1;
			if (UI.Button("CANCEL", Theme.ButtonTheme, topLeft, size, canCancel, false, false, Anchor.TopLeft)) buttonIndex = CancelIndex;
			if (UI.Button(confirmLabel, confirmTheme, topLeft + Vector2.right * (size.x + gap), size, canConfirm, false, false, Anchor.TopLeft)) buttonIndex = ConfirmIndex;
			UI.OverridePreviousBounds(Bounds2D.CreateFromTopLeftAndSize(topLeft, new Vector2(width, size.y)));

			if (useKeyboardShortcuts)
			{
				if (canCancel && KeyboardShortcuts.CancelShortcutTriggered) buttonIndex = CancelIndex;
				if (canConfirm && KeyboardShortcuts.ConfirmShortcutTriggered) buttonIndex = ConfirmIndex;
			}

			return buttonIndex switch
			{
				CancelIndex => CancelConfirmResult.Cancel,
				ConfirmIndex => CancelConfirmResult.Confirm,
				_ => CancelConfirmResult.None
			};
		}
	}
}