using System;
using System.Collections.Generic;
using System.Linq;
using DLS.Description;
using DLS.Game;
using DLS.SaveSystem;
using Seb.Types;
using Seb.Vis;
using Seb.Vis.UI;
using UnityEngine;

namespace DLS.Graphics
{
	// What the player has to know, or decide, when a project opens: that it was repaired, and that
	// there are changes from last time that were never saved. One notice after another.
	public static class NoticePopup
	{
		class Notice
		{
			public string Title;
			public string[] Lines;
			public string No; // null: there is nothing to choose
			public string Yes;
			public Action OnNo;
			public Action OnYes;
		}

		static readonly Queue<Notice> notices = new();

		public static void OnProjectOpened(Project project, RecoveryFile unsaved)
		{
			notices.Clear();
			if (project.repairs.Count > 0) notices.Enqueue(RepairNotice(project.repairs));
			if (unsaved != null)
			{
				string time = Autosave.DescribeTime(unsaved.Time, DateTime.Now);
				notices.Enqueue(new Notice
				{
					Title = "UNSAVED CHANGES FOUND",
					Lines = new[]
					{
						"The game closed before this chip was saved:",
						string.IsNullOrEmpty(unsaved.SavedName) ? "a new chip without a name" : unsaved.SavedName,
						$"Changes from {time}."
					},
					No = "DISCARD",
					Yes = "RESTORE",
					OnNo = () => Autosave.Discard(project),
					OnYes = () => Autosave.Restore(project, unsaved)
				});
			}

			if (notices.Count > 0) UIDrawer.SetActiveMenu(UIDrawer.MenuType.Notice);
		}

		static Notice RepairNotice(List<ProjectRepair.Removed> repairs)
		{
			const int shown = 3;
			List<string> lines = new() { "A chip was inside itself, so this project could not open." };
			lines.AddRange(repairs.Take(shown).Select(r => $"Taken out of {r.From}: {r.Name}"));
			if (repairs.Count > shown) lines.Add($"And {repairs.Count - shown} more.");
			lines.Add("The old versions are in the Deleted Chips folder.");
			return new Notice { Title = "PROJECT REPAIRED", Lines = lines.ToArray(), Yes = "OK" };
		}

		public static void DrawMenu()
		{
			if (notices.Count == 0)
			{
				UIDrawer.SetActiveMenu(UIDrawer.MenuType.None);
				return;
			}

			Notice notice = notices.Peek();
			MenuHelper.DrawBackgroundOverlay();
			const float width = 42;
			const float lineHeight = 2.1f;
			const float pad = 1.3f;
			DrawSettings.UIThemeDLS theme = DrawSettings.ActiveUITheme;
			const float scale = 0.82f;
			List<string> lines = notice.Lines.SelectMany(line => MobileTheme.Wrap(line, width - 2, scale)).ToList();
			float textHeight = lines.Count * lineHeight + pad * 2;
			Vector2 topLeft = MenuHelper.PopupCentre(textHeight / 2 + 3) + Vector2.left * (width / 2);

			using (UI.BeginBoundsScope(true))
			{
				Draw.ID panelID = UI.ReservePanel();
				SandwiredUI.DrawSectionHeader(notice.Title, topLeft, width, true);
				Vector2 textTop = topLeft + Vector2.down * 2.7f;
				UI.DrawPanel(textTop, new Vector2(width, textHeight), SandwiredUI.Surface, Anchor.TopLeft);
				for (int i = 0; i < lines.Count; i++)
				{
					Vector2 pos = textTop + new Vector2(width / 2, -pad - lineHeight * (i + 0.5f));
					string line = MobileTheme.Fit(lines[i], width - 2, scale);
					UI.DrawText(line, theme.FontRegular, theme.FontSizeRegular * scale, pos, Anchor.TextCentre, Color.white);
				}

				const float gap = DrawSettings.DefaultButtonSpacing;
				Vector2 buttonPos = textTop + Vector2.down * (textHeight + 1);
				bool no = notice.No != null && Button(notice.No, MobileTheme.WithFontScale(MobileTheme.Danger, 1 / 0.86f));
				bool yes = Button(notice.Yes, MobileTheme.WithFontScale(MobileTheme.Primary, 1 / 0.86f));
				MenuHelper.DrawReservedMenuPanel(panelID, UI.GetCurrentBoundsScope());

				// Escape only closes what needs no answer: it must not throw changes away.
				if (notice.No == null && KeyboardShortcuts.CancelShortcutTriggered) yes = true;
				if (no) Close(notice.OnNo);
				else if (yes || KeyboardShortcuts.ConfirmShortcutTriggered) Close(notice.OnYes);

				bool Button(string label, ButtonTheme buttonTheme)
				{
					float buttonWidth = notice.No == null ? width : (width - gap) / 2;
					bool pressed = UI.Button(label, buttonTheme, buttonPos, new Vector2(buttonWidth, MenuHelper.PopupButtonHeight), true, false, false, Anchor.TopLeft);
					buttonPos.x += buttonWidth + gap;
					return pressed;
				}
			}
		}

		static void Close(Action action)
		{
			notices.Dequeue();
			if (notices.Count == 0) UIDrawer.SetActiveMenu(UIDrawer.MenuType.None);
			action?.Invoke();
		}
	}
}
