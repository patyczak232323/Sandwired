using System;
using DLS.Game;
using Seb.Types;
using Seb.Vis;
using Seb.Vis.UI;
using UnityEngine;

namespace DLS.Graphics
{
	public static class UnsavedChangesPopup
	{
		static Action<bool> onClosedCallback; // false = cancel, true = continue

		public static void DrawMenu()
		{
			MenuHelper.DrawBackgroundOverlay();

			const float width = 36;
			string text = "This chip has changes that are not saved.\nSave them first?";
			Color textCol = new(1, 0.4f, 0.45f);
			Vector2 textPos = MenuHelper.PopupCentre(5);

			using (UI.BeginBoundsScope(true))
			{
				Draw.ID panelID = UI.ReservePanel();
				Draw.ID textBGPanelID = UI.ReservePanel();
				SandwiredUI.DrawSectionHeader("UNSAVED CHANGES", textPos + new Vector2(-width / 2, 5f), width, true);
				UI.DrawText(text, DrawSettings.ActiveUITheme.FontRegular, DrawSettings.ActiveUITheme.FontSizeRegular * 0.82f, textPos, Anchor.TextCentre, textCol);
				Bounds2D textBounds = Bounds2D.Grow(UI.PrevBounds, 1.5f);
				Bounds2D background = Bounds2D.CreateFromCentreAndSize(textPos, new Vector2(width, textBounds.Height));
				UI.ModifyPanel(textBGPanelID, background, SandwiredUI.Surface);

				const float gap = DrawSettings.DefaultButtonSpacing;
				Vector2 size = new((width - gap * 2) / 3, MenuHelper.PopupButtonHeight);
				Vector2 pos = background.BottomLeft + Vector2.down * 1;
				bool cancel = Button("CANCEL", DrawSettings.ActiveUITheme.ButtonTheme);
				bool discard = Button("DISCARD", MobileTheme.WithFontScale(MobileTheme.Danger, 1 / 0.86f));
				bool save = Button("SAVE", MobileTheme.WithFontScale(MobileTheme.Primary, 1 / 0.86f));

				MenuHelper.DrawReservedMenuPanel(panelID, UI.GetCurrentBoundsScope());

				if (cancel || KeyboardShortcuts.CancelShortcutTriggered) Close(false);
				else if (discard) Close(true);
				else if (save || KeyboardShortcuts.ConfirmShortcutTriggered) SaveAndClose();

				bool Button(string label, ButtonTheme theme)
				{
					bool pressed = UI.Button(label, theme, pos, size, true, false, false, Anchor.TopLeft);
					pos.x += size.x + gap;
					return pressed;
				}
			}
		}

		static void Close(bool proceed)
		{
			UIDrawer.SetActiveMenu(UIDrawer.MenuType.None);
			onClosedCallback?.Invoke(proceed);
		}

		static void SaveAndClose()
		{
			if (Project.ActiveProject.TrySaveEditedChip())
			{
				Close(true);
				return;
			}

			// It has no name yet, or cannot be saved as it is: the save menu goes on from here.
			Action<bool> callback = onClosedCallback;
			ChipSaveMenu.OpenAndThen(() => callback?.Invoke(true));
		}

		public static void OpenPopup(Action<bool> callback)
		{
			onClosedCallback = callback;
			UIDrawer.SetActiveMenu(UIDrawer.MenuType.UnsavedChanges);
		}

		// When the window is being closed. Cancel goes back to whatever menu was open.
		public static void OpenBeforeQuit()
		{
			UIDrawer.MenuType menu = UIDrawer.ActiveMenu;
			if (menu == UIDrawer.MenuType.UnsavedChanges) menu = UIDrawer.MenuType.None;

			OpenPopup(quit =>
			{
				if (quit) Main.QuitWithoutAsking();
				else UIDrawer.ReturnToMenu(menu);
			});
		}
	}
}
