using DLS.Game;
using Seb.Helpers;
using Seb.Types;
using Seb.Vis;
using Seb.Vis.UI;
using UnityEngine;

namespace DLS.Graphics
{
	public static class SandwiredUI
	{
		public const float SectionHeaderHeight = 2.15f;
		public const float InnerPad = 0.8f;

		public static Color Accent => DrawSettings.ActiveUITheme.MainMenuButtonTheme.buttonCols.hover;
		public static Color Surface => ColHelper.Darken(DrawSettings.ActiveUITheme.MenuPanelCol, 0.06f);
		public static Color SurfaceRaised => ColHelper.Darken(DrawSettings.ActiveUITheme.MenuPanelCol, 0.025f);
		public static Color DimText => new(1, 1, 1, 0.7f);
		public static Color SecondaryText => new(1, 1, 1, 0.84f);
		public static Color UnsavedText => Gold;
		// The gold of the logo: marks what is current or needs attention.
		public static Color Gold => new(1f, 0.79f, 0.28f);
		public static Color PausedText => new(0.62f, 0.7f, 1f);
		public static Color RunningText => new(0.36f, 0.8f, 0.5f);
		public static Color Screen => ColHelper.MakeCol255(17, 19, 25);

		static bool unsavedChanges;
		static float unsavedCheckTime = -1;
		static int unsavedCheckFingerprint;

		// Whether the open chip differs from its saved version. The full comparison serializes the
		// whole chip (seconds for a chip like PIX6), so it only runs when a cheap fingerprint of the
		// chip changed, at most twice a second, counted from when the last check finished.
		public static bool ActiveChipHasUnsavedChanges(Project project)
		{
			if (project == null) return false;
			if (unsavedCheckTime < 0 || Time.realtimeSinceStartup - unsavedCheckTime > 0.5f)
			{
				int fingerprint = project.EditedChipFingerprint();
				if (unsavedCheckTime < 0 || fingerprint != unsavedCheckFingerprint)
				{
					unsavedChanges = project.ActiveChipHasUnsavedChanges();
					unsavedCheckFingerprint = fingerprint;
				}

				unsavedCheckTime = Time.realtimeSinceStartup;
			}

			return unsavedChanges;
		}

		public static Bounds2D DrawSectionHeader(
			string title,
			Vector2 topLeft,
			float width,
			bool major = false,
			string rightText = null)
		{
			float height = major ? 2.7f : SectionHeaderHeight;
			return DrawSectionHeader(title, topLeft, width, height, major, rightText);
		}

		public static Bounds2D DrawSectionHeader(
			string title,
			Vector2 topLeft,
			float width,
			float height,
			bool major,
			string rightText = null)
		{
			DrawSettings.UIThemeDLS theme = DrawSettings.ActiveUITheme;
			Bounds2D bounds = Bounds2D.CreateFromTopLeftAndSize(topLeft, new Vector2(width, height));

			UI.DrawText(
				title,
				theme.FontBold,
				theme.FontSizeRegular * (major ? 0.86f : 0.72f),
				bounds.CentreLeft + Vector2.right * 0.5f,
				Anchor.TextCentreLeft,
				Color.white);

			if (!string.IsNullOrEmpty(rightText))
			{
				UI.DrawText(
					rightText,
					theme.FontRegular,
					theme.FontSizeRegular * 0.62f,
					bounds.CentreRight + Vector2.left * InnerPad,
					Anchor.TextCentreRight,
					SecondaryText);
			}

			// A thin rule, its start in gold.
			UI.DrawLine(bounds.BottomLeft, bounds.BottomRight, 0.06f, MobileTheme.LineCol);
			UI.DrawLine(bounds.BottomLeft, bounds.BottomLeft + Vector2.right * 2.6f, 0.12f, Gold);
			UI.OverridePreviousBounds(bounds);
			return bounds;
		}

		public static Bounds2D DrawCard(Vector2 topLeft, Vector2 size, bool raised = false)
		{
			UI.DrawPanel(topLeft, size, raised ? SurfaceRaised : Surface, Anchor.TopLeft);
			return UI.PrevBounds;
		}

		public static void DrawLabel(
			string text,
			Vector2 pos,
			bool bold = false,
			float scale = 0.68f,
			Color? colour = null,
			Anchor anchor = Anchor.TextCentreLeft)
		{
			DrawSettings.UIThemeDLS theme = DrawSettings.ActiveUITheme;
			UI.DrawText(
				text,
				bold ? theme.FontBold : theme.FontRegular,
				theme.FontSizeRegular * scale,
				pos,
				anchor,
				colour ?? SecondaryText);
		}

		public static void DrawFrame(Bounds2D bounds)
		{
			Color border = MobileTheme.LineCol;
			const float width = 0.05f;
			UI.DrawLine(bounds.BottomLeft, bounds.TopLeft, width, border);
			UI.DrawLine(bounds.TopLeft, bounds.TopRight, width, border);
			UI.DrawLine(bounds.TopRight, bounds.BottomRight, width, border);
			UI.DrawLine(bounds.BottomRight, bounds.BottomLeft, width, border);
			UI.OverridePreviousBounds(bounds);
		}
	}
}
