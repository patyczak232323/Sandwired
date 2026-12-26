using System.Collections.Generic;
using DLS.Game;
using Seb.Helpers;
using Seb.Types;
using Seb.Vis;
using Seb.Vis.UI;
using UnityEngine;

namespace DLS.Graphics
{
	// Where the desktop editor's bars and side panels sit on the 16:9 UI canvas, and the part of
	// the screen left for the board.
	public static class DesktopLayout
	{
		public const float TopBarHeight = 3.4f;
		public const float PartsPanelWidth = 17f;
		public const float InspectorWidth = 18.5f;

		const string PrefPartsPanel = "Desktop_PartsPanelOpen";
		const string PrefInspector = "Desktop_InspectorOpen";

		const float CanvasWidth = UI.DefaultWidth;
		const float CanvasHeight = UI.DefaultWidth * 9 / 16f;

		static int partsPanelOpen = -1;
		static int inspectorOpen = -1;

		public static bool PartsPanelOpen
		{
			get
			{
				if (partsPanelOpen < 0) partsPanelOpen = PlayerPrefs.GetInt(PrefPartsPanel, 1);
				return partsPanelOpen == 1;
			}
			set
			{
				partsPanelOpen = value ? 1 : 0;
				PlayerPrefs.SetInt(PrefPartsPanel, partsPanelOpen);
				PlayerPrefs.Save();
			}
		}

		public static bool InspectorOpen
		{
			get
			{
				if (inspectorOpen < 0) inspectorOpen = PlayerPrefs.GetInt(PrefInspector, 1);
				return inspectorOpen == 1;
			}
			set
			{
				inspectorOpen = value ? 1 : 0;
				PlayerPrefs.SetInt(PrefInspector, inspectorOpen);
				PlayerPrefs.Save();
			}
		}

		// Nothing can be added while looking inside a chip, so the parts panel steps aside then.
		public static bool PartsPanelShown(Project project) => PartsPanelOpen && project != null && project.CanEditViewedChip;
		public static bool InspectorShown(Project project) => InspectorOpen && project != null;

		public static void TogglePartsPanel() => PartsPanelOpen = !PartsPanelOpen;
		public static void ToggleInspector() => InspectorOpen = !InspectorOpen;

		// ---- Sliding ----
		// The side panels slide in from their edge of the screen and back out. 0 is out of sight,
		// 1 fully in; -1 until the first frame, so a panel that starts open does not slide in.

		const float SlideSeconds = 0.24f;
		static float partsSlide = -1;
		static float inspectorSlide = -1;
		static int slideFrame = -1;

		// Moves the panels a frame's worth towards where they should be. Called once a frame,
		// before anything is drawn.
		public static void Animate(Project project)
		{
			if (slideFrame == Time.frameCount) return;
			slideFrame = Time.frameCount;
			partsSlide = SlideTowards(partsSlide, PartsPanelShown(project));
			inspectorSlide = SlideTowards(inspectorSlide, InspectorShown(project));
		}

		static float SlideTowards(float slide, bool shown)
		{
			float target = shown ? 1 : 0;
			return slide < 0 ? target : Mathf.MoveTowards(slide, target, UIMotion.Step(SlideSeconds));
		}

		// Opening a project shows the panels where they are, without sliding.
		public static void ResetAnimation() => partsSlide = inspectorSlide = -1;

		// How much of each panel is on screen, eased: 0 hidden, 1 all of it.
		public static float PartsPanelReveal => partsSlide < 0 ? (PartsPanelShown(Project.ActiveProject) ? 1 : 0) : UIMotion.EaseInOut(partsSlide);
		public static float InspectorReveal => inspectorSlide < 0 ? (InspectorShown(Project.ActiveProject) ? 1 : 0) : UIMotion.EaseInOut(inspectorSlide);

		// The board between the bars and the panels, as far as they are on screen, in UI units.
		public static Rect BoardRectUI
		{
			get
			{
				float left = PartsPanelWidth * PartsPanelReveal;
				float right = CanvasWidth - InspectorWidth * InspectorReveal;
				return Rect.MinMaxRect(left, BottomBarUI.barHeight, right, CanvasHeight - TopBarHeight);
			}
		}

		// The same area in screen pixels. The UI canvas keeps 16:9 inside the window (with black
		// bars on the other sides), the way UI.CreateFixedAspectUIScope places it.
		public static Rect BoardRectPixels => CanvasToPixels(BoardRectUI);

		public static Rect Scaled(Rect rect, float scale) => new(rect.xMin * scale, rect.yMin * scale, rect.width * scale, rect.height * scale);

		public static Rect CanvasToPixels(Rect rect)
		{
			float screenW = Mathf.Max(1, Screen.width);
			float screenH = Mathf.Max(1, Screen.height);
			float canvasW = screenW;
			float canvasH = screenW * 9 / 16f;
			if (canvasH > screenH)
			{
				canvasH = screenH;
				canvasW = screenH * 16 / 9f;
			}

			Vector2 canvasMin = new((screenW - canvasW) / 2, (screenH - canvasH) / 2);
			Rect scaled = Scaled(rect, canvasW / CanvasWidth);
			return new Rect(canvasMin + scaled.position, scaled.size);
		}
	}

	// Timing for the interface's movements, the same whatever the frame rate.
	public static class UIMotion
	{
		// How far, 0 to 1, something that takes this long moves in one frame. A slow frame
		// counts as a tenth of a second, so nothing jumps after a hitch.
		public static float Step(float seconds) => Mathf.Min(Time.unscaledDeltaTime, 0.1f) / seconds;

		// Fast at first, gently into place.
		public static float EaseOut(float t) => 1 - (1 - t) * (1 - t) * (1 - t);

		// Gently away, fast in the middle, gently into place.
		public static float EaseInOut(float t) => t < 0.5f ? 4 * t * t * t : 1 - Mathf.Pow(-2 * t + 2, 3) / 2;

		// Moves a value towards a target that can change while it moves (a button sliding to
		// its new place): most of the way in about a tenth of a second, then exactly there.
		public static float Follow(float value, float target, float sharpness = 18)
		{
			float next = Mathf.Lerp(value, target, 1 - Mathf.Exp(-sharpness * Mathf.Min(Time.unscaledDeltaTime, 0.1f)));
			return Mathf.Abs(next - target) < 0.005f ? target : next;
		}

		public static Color WithAlpha(Color col, float alpha) => new(col.r, col.g, col.b, col.a * alpha);
	}

	// Buttons and text of the desktop editor's bars and panels.
	public static class DesktopTheme
	{
		public const float ButtonHeight = 2.5f;
		public const float TextScale = 0.66f;
		public const float SmallTextScale = 0.5f;

		public static ButtonTheme Neutral => MobileTheme.WithFontScale(MobileTheme.Neutral, 0.74f);
		public static ButtonTheme Quiet => MobileTheme.WithFontScale(MobileTheme.Quiet, 0.74f);
		public static ButtonTheme Primary => MobileTheme.WithFontScale(MobileTheme.Primary, 0.74f);
		public static ButtonTheme Danger => MobileTheme.WithFontScale(MobileTheme.Danger, 0.74f);
		public static ButtonTheme Toggle(bool on) => on ? Primary : Neutral;

		// A button that shows or hides a panel: calm either way, with a gold line under it while
		// the panel is shown.
		public static bool PanelButton(string label, bool shown, Vector2 topLeft, Vector2 size, bool enabled = true)
		{
			ButtonTheme theme = shown ? Neutral : Quiet;
			if (!shown) theme.textCols.normal = SandwiredUI.DimText;
			bool pressed = Button(label, theme, topLeft, size, enabled);
			Bounds2D bounds = UI.PrevBounds;
			if (shown) UI.DrawRoundedPanel(bounds.CentreBottom + Vector2.up * 0.12f, new Vector2(size.x - 1.2f, 0.16f), SandwiredUI.Gold, Anchor.Centre, 0.08f);
			UI.OverridePreviousBounds(bounds);
			return pressed;
		}

		// Clicks that land on an open context menu are the menu's.
		static bool IgnoreInputs => ContextMenu.HasFocus();

		public static bool Button(string label, ButtonTheme theme, Vector2 topLeft, Vector2 size, bool enabled = true) =>
			UI.Button(label, theme, topLeft, size, enabled, false, false, Anchor.TopLeft, false, 0, IgnoreInputs, false);

		// A button with a vector icon and an optional label; without a label the icon is centred.
		public static bool IconButton(string label, MobileIcon icon, ButtonTheme theme, Vector2 topLeft, Vector2 size, bool enabled = true)
		{
			bool hasLabel = !string.IsNullOrEmpty(label);
			float iconSize = Mathf.Min(size.y * 0.42f, 1.2f);
			const float iconGap = 0.55f;
			float labelOffset = hasLabel ? (iconSize + iconGap) / 2 : 0;
			bool pressed = UI.Button(label ?? string.Empty, theme, topLeft, size, enabled, false, false, Anchor.TopLeft, false, labelOffset, IgnoreInputs, false);
			Bounds2D bounds = UI.PrevBounds;

			float labelWidth = hasLabel ? UI.CalculateTextSize(label, theme.fontSize, theme.font).x : 0;
			float groupWidth = hasLabel ? iconSize + iconGap + labelWidth : iconSize;
			Vector2 iconCentre = new(bounds.Centre.x - groupWidth / 2 + iconSize / 2, bounds.Centre.y);
			MobileTheme.DrawIcon(icon, iconCentre, iconSize, enabled ? theme.textCols.normal : theme.textCols.inactive);

			UI.OverridePreviousBounds(bounds);
			return pressed;
		}

		public static float LabelButtonWidth(string label, ButtonTheme theme, bool withIcon) =>
			UI.CalculateTextSize(label, theme.fontSize, theme.font).x + (withIcon ? 2.9f : 1.8f);

		// Small text in the bars, panels and menus is drawn this much larger: a little for
		// everyone, more with large text turned on in the settings.
		public static float TextZoom => Main.ActiveAppSettings.LargeText ? 1.4f : 1.2f;

		// How much larger the rows that hold that text are.
		public static float RowZoom => Main.ActiveAppSettings.LargeText ? 1.35f : 1.18f;

		public static void Text(string text, Vector2 pos, float scale, Color col, Anchor anchor = Anchor.TextCentreLeft, bool bold = false) =>
			MobileTheme.Text(text, pos, scale * TextZoom, col, anchor, bold);

		public static float TextWidth(string text, float scale, bool bold = false) => MobileTheme.TextWidth(text, scale * TextZoom, bold);

		public static string Fit(string text, float width, float scale, bool bold = false) => MobileTheme.Fit(text, width, scale * TextZoom, bold);

		public static List<string> Wrap(string text, float width, float scale, bool bold = false) => MobileTheme.Wrap(text, width, scale * TextZoom, bold);

		// ---- Hover hints ----
		// A short label under a button the mouse rests on, with its shortcut. Buttons call Hint
		// right after they are drawn; DrawHint draws the one under the mouse on top of everything.

		const float HintDelay = 0.45f;
		static string hintText;
		static string hintShortcut;
		static Bounds2D hintAnchor;
		static int hintFrame = -1;
		static string hoverKey;
		static float hoverStartTime;

		public static void Hint(string text, string shortcut = null)
		{
			Bounds2D bounds = UI.PrevBounds;
			if (!UiHints.Enabled || ContextMenu.IsOpen || !UI.MouseInsideBounds(bounds)) return;

			if (hoverKey != text)
			{
				hoverKey = text;
				hoverStartTime = Time.unscaledTime;
			}

			hintText = text;
			hintShortcut = shortcut;
			hintAnchor = bounds;
			hintFrame = Time.frameCount;
		}

		public static void DrawHint()
		{
			if (!UiHints.Enabled || hintFrame != Time.frameCount)
			{
				hoverKey = null;
				return;
			}

			if (Time.unscaledTime - hoverStartTime < HintDelay || InputHelper.IsMouseHeld(MouseButton.Left)) return;

			const float scale = 0.5f;
			const float padX = 0.7f;
			float height = 1.9f * RowZoom;
			bool hasShortcut = !string.IsNullOrEmpty(hintShortcut);
			float textWidth = TextWidth(hintText, scale);
			float shortcutWidth = hasShortcut ? TextWidth(hintShortcut, scale) + 1.2f : 0;
			float width = textWidth + shortcutWidth + padX * 2;

			// Below the button, or above it when the button is at the bottom of the screen.
			bool below = hintAnchor.Bottom - height - 0.4f > 0;
			float top = below ? hintAnchor.Bottom - 0.35f : hintAnchor.Top + 0.35f + height;
			float left = Mathf.Clamp(hintAnchor.Centre.x - width / 2, 0.3f, UI.Width - width - 0.3f);

			Bounds2D card = MobileTheme.Card(new Vector2(left, top), new Vector2(width, height), Anchor.TopLeft);
			Text(hintText, card.CentreLeft + Vector2.right * padX, scale, Color.white);
			if (hasShortcut) Text(hintShortcut, card.CentreRight + Vector2.left * padX, scale, SandwiredUI.DimText, Anchor.TextCentreRight);
		}

		public static void Outline(Bounds2D bounds, Color col, float width = 0.06f)
		{
			UI.DrawLine(bounds.BottomLeft, bounds.TopLeft, width, col);
			UI.DrawLine(bounds.TopLeft, bounds.TopRight, width, col);
			UI.DrawLine(bounds.TopRight, bounds.BottomRight, width, col);
			UI.DrawLine(bounds.BottomRight, bounds.BottomLeft, width, col);
			UI.OverridePreviousBounds(bounds);
		}
	}
}
