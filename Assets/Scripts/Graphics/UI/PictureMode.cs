using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using DLS.Game;
using DLS.SaveSystem;
using Seb.Vis;
using Seb.Vis.UI;
using UnityEngine;

namespace DLS.Graphics
{
	// Taking pictures of a project for the gallery. The project is open and runs as usual, but
	// instead of the editor's bars there is only a strip with a button, which is not on the picture.
	public static class PictureMode
	{
		static string projectName;
		static readonly List<string> taken = new();
		static bool capturing;
		static string error;

		public static bool Active => projectName != null;

		// True during the frame the picture is taken in: then no interface is drawn.
		public static bool HidesInterface => capturing;

		public static void Start(string project)
		{
			taken.Clear();
			error = null;
			capturing = false;
			try
			{
				Main.CreateOrLoadProject(project);
				projectName = project;
			}
			catch (Exception e)
			{
				Debug.LogException(e);
				UIDrawer.SetActiveMenu(UIDrawer.MenuType.MainMenu);
			}
		}

		// Called when the main menu opens; true if that is the way back to sharing the project.
		public static bool Finish(out string project, out List<string> pictures)
		{
			project = projectName;
			pictures = taken;
			projectName = null;
			capturing = false;
			return project != null;
		}

		public static void Reset()
		{
			projectName = null;
			capturing = false;
			taken.Clear();
		}

		public static void Draw()
		{
			bool touch = MobileUI.IsActive;
			Rect safe = touch ? MobileUI.SafeRectUI : new Rect(0, 0, UI.Width, UI.Height);
			// Upright, the text does not fit beside the buttons and goes under them.
			bool upright = touch && MobileUI.Portrait;
			float barHeight = touch ? 6 : 3.6f;
			float height = barHeight + (upright ? 3.6f : 0);
			Vector2 topLeft = new(safe.xMin, safe.yMax);
			UI.StartNewLayer();
			UI.DrawPanel(topLeft, new Vector2(safe.width, height), MobileTheme.BarCol, Anchor.TopLeft);

			float buttonHeight = barHeight - 1.2f;
			float buttonWidth = upright ? (safe.width - 1.8f) / 2 : touch ? 15 : 14;
			ButtonTheme primary = touch ? MobileTheme.Primary : DesktopTheme.Primary;
			ButtonTheme neutral = touch ? MobileTheme.Neutral : DesktopTheme.Neutral;
			float x = safe.xMax - 0.6f - buttonWidth;
			bool done = UI.Button("DONE", neutral, new Vector2(x, safe.yMax - 0.6f), new Vector2(buttonWidth, buttonHeight), true, false, false, Anchor.TopLeft, false, 0, false, false);
			x -= buttonWidth + 0.6f;
			bool take = UI.Button("TAKE PICTURE", primary, new Vector2(x, safe.yMax - 0.6f), new Vector2(buttonWidth, buttonHeight), !capturing, false, false, Anchor.TopLeft, false, 0, false, false);

			string text = error ?? (taken.Count switch
			{
				0 => "Move and zoom the board until it looks good, then take a picture.",
				1 => "One picture taken. Take another, or press DONE.",
				_ => "Pictures are taken. Take another, or press DONE."
			});
			const float scale = 0.62f;
			Color textCol = error != null ? SandwiredUI.Gold : SandwiredUI.SecondaryText;
			if (upright)
			{
				float lineY = safe.yMax - barHeight - 0.5f;
				foreach (string line in MobileTheme.Wrap(text, safe.width - 2, scale))
				{
					MobileTheme.Text(line, new Vector2(safe.xMin + 1, lineY), scale, textCol);
					lineY -= 1.6f;
				}
			}
			else MobileTheme.Text(MobileTheme.Fit(text, x - safe.xMin - 2, scale), new Vector2(safe.xMin + 1, safe.yMax - height / 2), scale, textCol);

			if (take)
			{
				capturing = true;
				error = null;
				UnityMain.instance.StartCoroutine(Capture());
			}
			else if (done) BottomBarUI.ExitToMainMenu();
		}

		static IEnumerator Capture()
		{
			// This frame still has the strip on it; the next one has nothing but the board.
			yield return null;
			yield return new WaitForEndOfFrame();
			Texture2D texture = null;
			try
			{
				string folder = SavePaths.GetExportsPath(projectName);
				Directory.CreateDirectory(folder);
				string path = SaveUtils.EnsureUniqueFileName(Path.Combine(folder, "Picture.png"));
				texture = ScreenCapture.CaptureScreenshotAsTexture();
				File.WriteAllBytes(path, texture.EncodeToPNG());
				WebStorage.MarkDirty();
				taken.Add(path);
			}
			catch (Exception e)
			{
				Debug.LogWarning("Could not take a picture: " + e);
				error = "Could not take the picture.";
			}
			finally
			{
				if (texture != null) UnityEngine.Object.Destroy(texture);
				capturing = false;
			}
		}
	}
}
