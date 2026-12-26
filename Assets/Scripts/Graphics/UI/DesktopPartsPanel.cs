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
	// The desktop editor's parts panel, down the left of the board: every chip that can be added,
	// grouped by collection. Click a chip and then the board to place it, or drag it onto the board.
	// Dragged within the panel, a chip takes a new place in its collection or moves to another
	// one; dropped on the bottom bar, it is starred there. The panel slides away to the left edge
	// of the screen, where a small tab brings it back.
	public static class DesktopPartsPanel
	{
		const float HeaderHeight = 2.8f;
		static float SectionHeight => 2.1f * DesktopTheme.RowZoom;
		// One line a chip, so about twice as many fit; what a chip does is shown in the strip at the
		// bottom of the panel for the chip under the mouse.
		static float RowHeight => 1.75f * DesktopTheme.RowZoom;
		static float InfoHeight => 3.6f * DesktopTheme.RowZoom;
		const float RowGap = 0.15f;
		const float Pad = 0.35f;
		const float DragThreshold = 0.8f;
		const float ScrollSpeed = 2.6f;
		// A chip dragged this close to the top or bottom of the list scrolls it, this fast (units a second).
		const float EdgeScrollZone = 1.6f;
		const float EdgeScrollSpeed = 22f;

		// The tab on the left edge of the board that shows the hidden panel.
		const float TabWidth = 1.15f;
		const float TabHeight = 5.2f;

		// How long a section takes to open or close, in seconds.
		const float OpenSeconds = 0.2f;

		const string OtherCollectionName = "OTHER";
		// A key no collection can have, shown as MY CHIPS.
		const string MyChipsSection = "\u0001MY CHIPS";

		enum RowKind
		{
			Section,
			Chip
		}

		readonly struct Row
		{
			public readonly RowKind Kind;
			public readonly string Name;
			public readonly int Count;
			// For a chip: the section it is listed in.
			public readonly string Section;

			public Row(RowKind kind, string name, int count = 0, string section = null)
			{
				Kind = kind;
				Name = name;
				Count = count;
				Section = section;
			}

			public string Key => Kind == RowKind.Section ? Name : Section + "\n" + Name;
		}

		// Where a row is this frame. A section that is opening or closing shows only part of its
		// chips: they slide out from under the header and are cut off at ClipBottom.
		readonly struct Placed
		{
			public readonly Row Row;
			public readonly float Top;
			public readonly float ClipTop;
			public readonly float ClipBottom;

			public Placed(Row row, float top, float clipTop, float clipBottom)
			{
				Row = row;
				Top = top;
				ClipTop = clipTop;
				ClipBottom = clipBottom;
			}
		}

		// Where a chip dragged within the list would go: a gap in a collection (shown as a line
		// between rows), or the end of a closed collection (its header is outlined).
		struct Drop
		{
			public bool Valid;
			public string Section;
			public int Gap;
			public bool OnHeader;
			public float LineY; // in list content space, like Placed.Top
			public float HeaderTop;
		}

		static readonly List<Row> rows = new();
		static readonly List<Placed> placed = new();
		// How far each section is open, 0 to 1, moving towards IsOpen over OpenSeconds.
		static readonly Dictionary<string, float> openness = new();
		static readonly List<string> sectionChips = new();
		// Sections the user closed; IN/OUT, BASIC and MY CHIPS start open, the others closed.
		static readonly HashSet<string> toggledSections = new();
		static readonly string[] sectionsOpenAtStart = { "BASIC", "IN/OUT", MyChipsSection };

		static float scroll;
		static string pressedChip;
		static string pressedChipSection;
		static string pressedSection;
		static Vector2 pressStart;
		static Vector2 pressOffset; // from the mouse to the top left of the pressed row
		static bool dragging;
		static bool dragPlacing;
		static bool dragOverBar;
		static string armedChip;
		static Drop drop;
		static bool markerShown;
		static Rect markerList;
		static float markerOffset;
		static float dropLineY = float.NaN;

		// Rows slide to their new places after a drop: how far each still is from it.
		static readonly Dictionary<string, float> rowShift = new();
		static readonly List<string> shiftKeys = new();
		static Dictionary<string, float> topsBeforeDrop;
		static float tabHover;

		public static void ClearArmed() => armedChip = null;

		public static void Reset()
		{
			scroll = 0;
			openness.Clear();
			rowShift.Clear();
			topsBeforeDrop = null;
			ClearPress();
			dragPlacing = false;
			armedChip = null;
		}

		static void ClearPress()
		{
			pressedChip = pressedChipSection = pressedSection = null;
			dragging = false;
			dragOverBar = false;
			drop = default;
			dropLineY = float.NaN;
		}

		// Slides out past the left edge of the screen when hidden.
		static Rect PanelRect
		{
			get
			{
				float left = -DesktopLayout.PartsPanelWidth * (1 - DesktopLayout.PartsPanelReveal);
				return Rect.MinMaxRect(left, BottomBarUI.barHeight, left + DesktopLayout.PartsPanelWidth, UI.Height - DesktopLayout.TopBarHeight);
			}
		}

		public static void Draw(Project project)
		{
			bool shown = DesktopLayout.PartsPanelShown(project);
			if (!shown)
			{
				dragPlacing = false;
				ClearPress();
			}

			float reveal = DesktopLayout.PartsPanelReveal;
			// The tab first, so that it slides out from under the panel.
			if (project.CanEditViewedChip && reveal < 1) DrawEdgeTab(reveal);
			if (reveal > 0) DrawPanel(project, shown && reveal >= 1);
		}

		static void DrawPanel(Project project, bool interactive)
		{
			Rect panel = PanelRect;
			UI.DrawPanel(new Vector2(panel.xMin, panel.yMax), panel.size, MobileTheme.PanelCol, Anchor.TopLeft);
			UI.DrawLine(new Vector2(panel.xMax, panel.yMin), new Vector2(panel.xMax, panel.yMax), 0.06f, MobileTheme.LineCol);

			bool inOtherMenu = UIDrawer.ActiveMenu is not (UIDrawer.MenuType.None or UIDrawer.MenuType.BottomBarMenuPopup);
			if (!project.controller.IsPlacingElements && !dragPlacing) armedChip = null;

			using (UI.BeginDisabledScope(inOtherMenu))
			{
				DrawHeader(panel);

				Rect list = Rect.MinMaxRect(panel.xMin + Pad, panel.yMin + Pad + InfoHeight + 0.5f, panel.xMax - Pad, panel.yMax - HeaderHeight);
				CollectRows(project);
				LayOut(list);
				if (interactive && !inOtherMenu && !ContextMenu.HasFocus()) HandleInput(project, list);
				else if (dragging) ClearPress();
				infoChip = null;
				DrawRows(project, list);
				DrawInfo(project, Rect.MinMaxRect(panel.xMin + Pad, panel.yMin + Pad, panel.xMax - Pad, panel.yMin + Pad + InfoHeight));
			}
		}

		static void DrawHeader(Rect panel)
		{
			float centreY = panel.yMax - HeaderHeight / 2;
			DesktopTheme.Text("PARTS", new Vector2(panel.xMin + 0.9f, centreY), 0.46f, SandwiredUI.SecondaryText, Anchor.TextCentreLeft, true);

			// At the right end, an arrow that slides the panel away to the left edge.
			Vector2 hideSize = new(1.9f, 1.9f);
			Vector2 hidePos = new(panel.xMax - Pad - hideSize.x, centreY + hideSize.y / 2);
			if (DesktopTheme.IconButton(null, MobileIcon.Back, DesktopTheme.Quiet, hidePos, hideSize))
			{
				DesktopLayout.TogglePartsPanel();
			}

			DesktopTheme.Hint("Hide the parts panel", ShortcutText(ShortcutAction.TogglePartsPanel));

			Vector2 findSize = new(DesktopTheme.LabelButtonWidth("FIND", DesktopTheme.Quiet, true), 1.9f);
			Vector2 findPos = new(hidePos.x - 0.25f - findSize.x, centreY + findSize.y / 2);
			if (DesktopTheme.IconButton("FIND", MobileIcon.Search, DesktopTheme.Quiet, findPos, findSize))
			{
				Project.ActiveProject.controller.CancelEverything();
				UIDrawer.SetActiveMenu(UIDrawer.MenuType.Search);
			}

			DesktopTheme.Hint("Find a chip by name", ShortcutText(ShortcutAction.Search));
		}

		static string ShortcutText(ShortcutAction action) => KeyboardShortcuts.GetBinding(action).IsBound ? KeyboardShortcuts.GetBindingDisplayString(action) : null;

		// While the panel is hidden: a tab on the left edge of the board, with an arrow pointing
		// right, that slides the panel back. It tucks under the panel as the panel comes out.
		static void DrawEdgeTab(float reveal)
		{
			float tucked = UIMotion.EaseInOut(Mathf.Clamp01(reveal * 3));
			if (tucked >= 1) return;

			bool inOtherMenu = UIDrawer.ActiveMenu is not (UIDrawer.MenuType.None or UIDrawer.MenuType.BottomBarMenuPopup);
			Rect board = DesktopLayout.BoardRectUI;
			Vector2 mouse = UI.ScreenToUISpace(InputHelper.MousePos);
			float width = TabWidth + 0.35f * tabHover;
			float edge = Mathf.Max(0, PanelRect.xMax);
			float right = edge + width * (1 - tucked);
			float centreY = (BottomBarUI.barHeight + UI.Height - DesktopLayout.TopBarHeight) / 2;

			bool hover = !inOtherMenu && mouse.x >= 0 && mouse.x <= right && Mathf.Abs(mouse.y - centreY) <= TabHeight / 2 && board.Contains(mouse);
			tabHover = UIMotion.Follow(tabHover, hover ? 1 : 0, 24);

			// Wider than it shows, so its rounded left end is off the screen.
			const float hiddenPart = 0.5f;
			Vector2 topLeft = new(right - width - hiddenPart, centreY + TabHeight / 2);
			Vector2 size = new(width + hiddenPart, TabHeight);
			if (DesktopTheme.Button(string.Empty, DesktopTheme.Neutral, topLeft, size, !inOtherMenu))
			{
				DesktopLayout.PartsPanelOpen = true;
			}

			Bounds2D bounds = UI.PrevBounds;
			Vector2 c = new(right - width / 2 + 0.05f * tabHover, centreY);
			Color arrowCol = hover ? Color.white : SandwiredUI.SecondaryText;
			const float t = 0.12f;
			UI.DrawLine(new Vector2(c.x - 0.18f, c.y + 0.42f), new Vector2(c.x + 0.2f, c.y), t, arrowCol);
			UI.DrawLine(new Vector2(c.x + 0.2f, c.y), new Vector2(c.x - 0.18f, c.y - 0.42f), t, arrowCol);
			UI.OverridePreviousBounds(bounds);
			if (!inOtherMenu) DesktopTheme.Hint("Show the parts panel", ShortcutText(ShortcutAction.TogglePartsPanel));
		}

		// ---- Contents ----

		static bool IsOpen(string section)
		{
			bool openAtStart = System.Array.IndexOf(sectionsOpenAtStart, section) >= 0;
			return openAtStart != toggledSections.Contains(section);
		}

		static void ToggleSection(string section)
		{
			if (!toggledSections.Remove(section)) toggledSections.Add(section);
		}

		// 0 closed, 1 open; starts where the section is, so nothing animates on the first frame.
		static float Openness(string section) => openness.TryGetValue(section, out float amount) ? amount : IsOpen(section) ? 1 : 0;

		static float Ease(float t) => UIMotion.EaseOut(t);

		static void AnimateSections()
		{
			float step = UIMotion.Step(OpenSeconds);
			foreach (Row row in rows)
			{
				if (row.Kind != RowKind.Section) continue;
				openness[row.Name] = Mathf.MoveTowards(Openness(row.Name), IsOpen(row.Name) ? 1 : 0, step);
			}
		}

		// The project's collections, then MY CHIPS with every chip the user has made. OTHER, where
		// saved chips go by default, is only listed if it holds built-in chips as well.
		static void CollectRows(Project project)
		{
			rows.Clear();
			bool otherHasBuiltins = false;

			foreach (ChipCollection collection in project.description.ChipCollections)
			{
				if (ChipDescription.NameMatch(collection.Name, OtherCollectionName))
				{
					otherHasBuiltins = collection.Chips.Exists(c => project.chipLibrary.IsBuiltinChip(c));
					continue;
				}

				AddSection(project, collection.Name, collection.Chips);
			}

			sectionChips.Clear();
			foreach (ChipDescription chip in project.chipLibrary.allChips)
			{
				if (chip.ChipType == ChipType.Custom) sectionChips.Add(chip.Name);
			}

			sectionChips.Sort(System.StringComparer.OrdinalIgnoreCase);
			AddSection(project, MyChipsSection, new List<string>(sectionChips));

			if (otherHasBuiltins)
			{
				foreach (ChipCollection collection in project.description.ChipCollections)
				{
					if (ChipDescription.NameMatch(collection.Name, OtherCollectionName)) AddSection(project, collection.Name, collection.Chips);
				}
			}
		}

		static void AddSection(Project project, string name, List<string> chips)
		{
			int count = 0;
			foreach (string chip in chips)
			{
				if (project.chipLibrary.HasChip(chip)) count++;
			}

			rows.Add(new Row(RowKind.Section, name, count));
			// A closing section keeps its chips until it has closed.
			if (!IsOpen(name) && Openness(name) <= 0) return;

			foreach (string chip in chips)
			{
				if (project.chipLibrary.HasChip(chip)) rows.Add(new Row(RowKind.Chip, chip, section: name));
			}
		}

		static float RowSize(Row row) => (row.Kind == RowKind.Section ? SectionHeight : RowHeight) + RowGap;

		// Places every row for this frame, with list.yMax at the top of the content (before
		// scrolling). Each section's chips form a block that is shown to the eased openness:
		// the block slides down from under its header and is cut off below what is shown.
		static void LayOut(Rect list)
		{
			AnimateSections();
			placed.Clear();
			float y = 0;
			for (int i = 0; i < rows.Count;)
			{
				Row section = rows[i];
				placed.Add(new Placed(section, y, y, y - SectionHeight));
				y -= RowSize(section);
				i++;

				int first = i;
				float blockHeight = 0;
				for (; i < rows.Count && rows[i].Kind == RowKind.Chip; i++) blockHeight += RowSize(rows[i]);
				if (i == first) continue;

				float shown = blockHeight * Ease(Openness(section.Name));
				float rowTop = y + (blockHeight - shown);
				for (int k = first; k < i; k++)
				{
					placed.Add(new Placed(rows[k], rowTop, y, y - shown));
					rowTop -= RowSize(rows[k]);
				}

				y -= shown;
			}

			laidOutHeight = -y;
			AnimateRowShifts();
		}

		// After a drop, each row that moved starts where it was and slides to its new place.
		static void AnimateRowShifts()
		{
			if (topsBeforeDrop != null)
			{
				foreach (Placed p in placed)
				{
					if (!topsBeforeDrop.TryGetValue(p.Row.Key, out float before)) continue;
					float shift = before - p.Top;
					if (Mathf.Abs(shift) > 0.01f) rowShift[p.Row.Key] = shift;
				}

				topsBeforeDrop = null;
				return;
			}

			shiftKeys.Clear();
			shiftKeys.AddRange(rowShift.Keys);
			foreach (string key in shiftKeys)
			{
				float shift = UIMotion.Follow(rowShift[key], 0, 16);
				if (shift == 0) rowShift.Remove(key);
				else rowShift[key] = shift;
			}
		}

		static void RememberRowPlaces()
		{
			topsBeforeDrop = new Dictionary<string, float>();
			foreach (Placed p in placed)
			{
				float shift = rowShift.TryGetValue(p.Row.Key, out float s) ? s : 0;
				topsBeforeDrop[p.Row.Key] = p.Top + shift;
			}
		}

		static float laidOutHeight;
		// The chip the info strip is about this frame: the one under the mouse, else the one being placed.
		static string infoChip;

		static float ContentHeight() => laidOutHeight;

		// The row at a point of the list, or -1: only the part of a row that is shown counts.
		static int RowAt(Rect list, Vector2 point)
		{
			if (!list.Contains(point)) return -1;
			float offset = list.yMax + scroll;
			for (int i = 0; i < placed.Count; i++)
			{
				Placed p = placed[i];
				float height = RowSize(p.Row) - RowGap;
				float top = Mathf.Min(p.Top, p.ClipTop) + offset;
				// The gap under a row counts as the row, so a dragged chip always finds a place.
				float bottom = Mathf.Max(p.Top - height - RowGap, p.ClipBottom) + offset;
				if (point.y <= top && point.y >= bottom) return i;
			}

			return -1;
		}

		// ---- Input ----

		static void HandleInput(Project project, Rect list)
		{
			Vector2 mouse = UI.ScreenToUISpace(InputHelper.MousePos);
			ChipInteractionController controller = project.controller;

			if (list.Contains(mouse) && InputHelper.MouseScrollDelta.y != 0)
			{
				scroll -= InputHelper.MouseScrollDelta.y * ScrollSpeed;
			}

			if (InputHelper.IsMouseDownThisFrame(MouseButton.Left))
			{
				ClearPress();
				int index = RowAt(list, mouse);
				if (index >= 0)
				{
					Row row = placed[index].Row;
					if (row.Kind == RowKind.Section) pressedSection = row.Name;
					else
					{
						pressedChip = row.Name;
						pressedChipSection = row.Section;
					}

					pressStart = mouse;
					pressOffset = new Vector2(list.xMin, placed[index].Top + list.yMax + scroll) - mouse;
				}
			}
			else if (InputHelper.IsMouseDownThisFrame(MouseButton.Right))
			{
				int index = RowAt(list, mouse);
				if (index >= 0 && placed[index].Row.Kind == RowKind.Chip)
				{
					ContextMenu.OpenBottomBarContextMenu(placed[index].Row.Name, false, true);
				}
			}

			if (KeyboardShortcuts.CancelShortcutTriggered && dragging)
			{
				if (dragPlacing) controller.CancelEverything();
				dragPlacing = false;
				armedChip = null;
				ClearPress();
				return;
			}

			// Moving a pressed chip far enough picks it up.
			if (pressedChip != null && !dragging && InputHelper.IsMouseHeld(MouseButton.Left) && (mouse - pressStart).magnitude > DragThreshold)
			{
				dragging = true;
				if (controller.IsPlacingElements) controller.CancelEverything();
				armedChip = null;
			}

			if (dragging && InputHelper.IsMouseHeld(MouseButton.Left)) UpdateDrag(project, list, mouse);

			if (!InputHelper.IsMouseUpThisFrame(MouseButton.Left)) return;

			if (dragging) FinishDrag(project, list, mouse);
			else
			{
				int index = RowAt(list, mouse);
				Row? released = index >= 0 ? placed[index].Row : null;

				if (pressedSection != null && released is { Kind: RowKind.Section } section && section.Name == pressedSection)
				{
					ToggleSection(pressedSection);
				}
				else if (pressedChip != null && released is { Kind: RowKind.Chip } chipRow && chipRow.Name == pressedChip && project.ViewedChip.CanAddSubchip(pressedChip))
				{
					// A click picks the chip up to be placed with a click on the board; clicking it again puts it back.
					bool wasArmed = armedChip == pressedChip && controller.IsPlacingElements;
					controller.CancelEverything();
					MobilePalette.ClearArmed();
					armedChip = null;
					if (!wasArmed)
					{
						controller.StartPlacing(pressedChip);
						SearchPopup.AddRecentChip(pressedChip);
						armedChip = pressedChip;
					}
				}
			}

			dragPlacing = false;
			ClearPress();
		}

		// Over the board the dragged chip becomes the real thing, placed where it is let go; over
		// the list it shows where it would go; over the bottom bar, where it would be starred.
		static void UpdateDrag(Project project, Rect list, Vector2 mouse)
		{
			ChipInteractionController controller = project.controller;
			bool overPanel = PanelRect.Contains(mouse);
			dragOverBar = BottomBarUI.MouseIsOverBar();
			bool overBoard = !overPanel && !dragOverBar && DesktopLayout.BoardRectUI.Contains(mouse);

			if (overBoard && project.ViewedChip.CanAddSubchip(pressedChip))
			{
				if (!dragPlacing)
				{
					controller.CancelEverything();
					MobilePalette.ClearArmed();
					controller.StartPlacing(pressedChip);
					SearchPopup.AddRecentChip(pressedChip);
					armedChip = pressedChip;
					dragPlacing = true;
				}
			}
			else if (dragPlacing)
			{
				controller.CancelEverything();
				armedChip = null;
				dragPlacing = false;
			}

			if (dragOverBar) BottomBarUI.ShowDragFromPanel(pressedChip);

			drop = list.Contains(mouse) ? FindDrop(project, list, mouse) : default;

			// Near the top or bottom of the list, it scrolls to reach the rest.
			if (overPanel && mouse.x >= list.xMin && mouse.x <= list.xMax)
			{
				float dt = Mathf.Min(Time.unscaledDeltaTime, 0.1f);
				if (mouse.y > list.yMax - EdgeScrollZone && mouse.y < list.yMax + HeaderHeight) scroll -= EdgeScrollSpeed * dt;
				else if (mouse.y < list.yMin + EdgeScrollZone && mouse.y > list.yMin - InfoHeight) scroll += EdgeScrollSpeed * dt;
			}
		}

		static void FinishDrag(Project project, Rect list, Vector2 mouse)
		{
			ChipInteractionController controller = project.controller;
			if (dragPlacing)
			{
				bool overBoard = !PanelRect.Contains(mouse) && !BottomBarUI.MouseIsOverBar() && DesktopLayout.BoardRectUI.Contains(mouse);
				if (!overBoard) controller.CancelEverything();
				else controller.TryFinishPlacing(); // overlapping something: it stays on the mouse to be placed with a click
			}
			else if (BottomBarUI.MouseIsOverBar())
			{
				BottomBarUI.DropFromPanel(project, pressedChip);
			}
			else if (list.Contains(mouse))
			{
				Drop target = FindDrop(project, list, mouse);
				if (target.Valid) MoveChip(project, pressedChip, target);
			}
		}

		// Where in the list a chip let go at this point would go.
		static Drop FindDrop(Project project, Rect list, Vector2 mouse)
		{
			int index = RowAt(list, mouse);
			if (index < 0) return default;

			Placed p = placed[index];
			Row row = p.Row;
			float offset = list.yMax + scroll;

			if (row.Kind == RowKind.Section)
			{
				ChipCollection header = row.Name == MyChipsSection ? null : project.description.FindCollection(row.Name);
				if (header == null) return default;

				// An open section with chips takes it at the top; a closed or empty one at the end.
				if (IsOpen(row.Name) && row.Count > 0)
				{
					return new Drop { Valid = true, Section = row.Name, Gap = 0, LineY = p.Top - SectionHeight - RowGap / 2 };
				}

				return new Drop { Valid = true, Section = row.Name, Gap = header.Chips.Count, OnHeader = true, HeaderTop = p.Top };
			}

			// MY CHIPS lists every chip by name, so it has no order to change.
			if (row.Section == MyChipsSection) return default;
			ChipCollection collection = project.description.FindCollection(row.Section);
			if (collection == null) return default;

			int chipIndex = collection.Chips.FindIndex(c => ChipDescription.NameMatch(c, row.Name));
			if (chipIndex < 0) return default;

			bool below = mouse.y < p.Top + offset - RowHeight / 2;
			return new Drop
			{
				Valid = true,
				Section = row.Section,
				Gap = chipIndex + (below ? 1 : 0),
				LineY = below ? p.Top - RowHeight - RowGap / 2 : p.Top + RowGap / 2
			};
		}

		static void MoveChip(Project project, string chipName, Drop target)
		{
			ChipCollection collection = project.description.FindCollection(target.Section);
			if (collection == null) return;

			RememberRowPlaces();
			if (project.description.MoveChipToCollection(chipName, collection, target.Gap))
			{
				project.SaveCurrentProjectDescription();
				// Dropped on a closed section: it opens to show where the chip went.
				if (!IsOpen(target.Section)) ToggleSection(target.Section);
			}
			else topsBeforeDrop = null;
		}

		// ---- Drawing ----

		static void DrawRows(Project project, Rect list)
		{
			float contentHeight = ContentHeight();
			scroll = Mathf.Clamp(scroll, 0, Mathf.Max(0, contentHeight - list.height));
			Vector2 mouse = UI.ScreenToUISpace(InputHelper.MousePos);
			bool menuFree = UIDrawer.ActiveMenu is UIDrawer.MenuType.None or UIDrawer.MenuType.BottomBarMenuPopup;
			int hovered = menuFree && !dragging && !BottomBarUI.IsDragging ? RowAt(list, mouse) : -1;

			float offset = list.yMax + scroll;
			// Part of the list can be off the screen while the panel slides.
			Vector2 maskMin = new(Mathf.Max(0, list.xMin), list.yMin);

			// Rows of sections that are open or closed share the list's mask, as always.
			using (UI.CreateMaskScopeMinMax(maskMin, list.max))
			{
				for (int i = 0; i < placed.Count; i++)
				{
					if (!IsMoving(placed[i])) DrawPlaced(project, placed[i], list, offset, i == hovered);
				}

				DrawDropMarker(list, offset);
			}

			// The chips of a section that is opening or closing are cut off where its block
			// ends, one mask per section.
			for (int i = 0; i < placed.Count;)
			{
				if (!IsMoving(placed[i]))
				{
					i++;
					continue;
				}

				float clipTop = Mathf.Min(list.yMax, placed[i].ClipTop + offset);
				float clipBottom = Mathf.Max(list.yMin, placed[i].ClipBottom + offset);
				int end = i;
				while (end < placed.Count && IsMoving(placed[end]) && placed[end].Row.Section == placed[i].Row.Section) end++;

				if (clipTop > clipBottom)
				{
					using (UI.CreateMaskScopeMinMax(new Vector2(maskMin.x, clipBottom), new Vector2(list.xMax, clipTop)))
					{
						for (int k = i; k < end; k++) DrawPlaced(project, placed[k], list, offset, k == hovered);
					}
				}

				i = end;
			}

			// A hint that the list continues below.
			if (contentHeight - scroll > list.height + 0.1f)
			{
				UI.DrawPanel(new Vector2(list.center.x, list.yMin - 0.1f), new Vector2(list.width, 0.18f), SandwiredUI.Accent * 0.8f, Anchor.CentreTop); // under the list, not over its last row
			}
		}

		// Where a dragged chip would go: a line between rows, or an outline round a closed section.
		static void DrawDropMarker(Rect list, float offset)
		{
			markerShown = false;
			if (!dragging || dragPlacing || !drop.Valid)
			{
				dropLineY = float.NaN;
				return;
			}

			if (drop.OnHeader) dropLineY = float.NaN;
			else dropLineY = float.IsNaN(dropLineY) ? drop.LineY : UIMotion.Follow(dropLineY, drop.LineY, 30);

			markerShown = true;
			markerList = list;
			markerOffset = offset;
			PaintDropMarker();
		}

		// The marker is painted again over the dragged card, which would otherwise hide it.
		static void PaintDropMarker()
		{
			if (!markerShown) return;

			Color col = SandwiredUI.Accent;
			Rect list = markerList;
			if (drop.OnHeader)
			{
				Bounds2D header = Bounds2D.CreateFromTopLeftAndSize(new Vector2(list.xMin, drop.HeaderTop + markerOffset), new Vector2(list.width, SectionHeight));
				DesktopTheme.Outline(header, col, 0.1f);
				return;
			}

			float y = dropLineY + markerOffset;
			if (y < list.yMin || y > list.yMax) return;
			UI.DrawRoundedPanel(new Vector2(list.xMin + 0.2f, y), new Vector2(list.width - 0.2f, 0.14f), col, Anchor.CentreLeft, 0.07f);
			UI.DrawCircle(new Vector2(list.xMin + 0.2f, y), 0.2f, col);
		}

		// A chip of a section that is neither fully open nor closed.
		static bool IsMoving(Placed p) => p.Row.Kind == RowKind.Chip && Openness(p.Row.Section) is > 0 and < 1;

		static void DrawPlaced(Project project, Placed p, Rect list, float offset, bool hovered)
		{
			float shift = rowShift.TryGetValue(p.Row.Key, out float s) ? s : 0;
			float top = p.Top + shift + offset;
			if (top - (RowSize(p.Row) - RowGap) >= list.yMax || top <= list.yMin) return;
			if (p.Row.Kind == RowKind.Section) DrawSection(p.Row, new Vector2(list.xMin, top), list.width, hovered);
			else
			{
				bool lifted = dragging && !dragPlacing && p.Row.Name == pressedChip && p.Row.Section == pressedChipSection;
				DrawChip(project, p.Row.Name, new Vector2(list.xMin, top), list.width, hovered, lifted);
			}
		}

		static void DrawSection(Row row, Vector2 topLeft, float width, bool hovered)
		{
			Bounds2D bounds = Bounds2D.CreateFromTopLeftAndSize(topLeft, new Vector2(width, SectionHeight));
			if (hovered) UI.DrawPanel(bounds, MobileTheme.CardCol);

			// The arrow turns from pointing right (closed) to pointing down (open) as it opens.
			Vector2 arrowCentre = bounds.CentreLeft + Vector2.right * 0.75f;
			const float s = 0.32f;
			float turn = (1 - Ease(Openness(row.Name))) * Mathf.PI / 2;
			Vector2 Arrow(Vector2 point) => arrowCentre + new Vector2(
				point.x * Mathf.Cos(turn) - point.y * Mathf.Sin(turn),
				point.x * Mathf.Sin(turn) + point.y * Mathf.Cos(turn));
			UI.DrawTriangle(Arrow(new Vector2(-s, s * 0.6f)), Arrow(new Vector2(s, s * 0.6f)), Arrow(new Vector2(0, -s * 0.7f)), SandwiredUI.SecondaryText);

			string name = row.Name == MyChipsSection ? "MY CHIPS" : row.Name;
			DesktopTheme.Text(DesktopTheme.Fit(name, width - 4f, 0.46f, true), bounds.CentreLeft + Vector2.right * 1.5f, 0.46f, Color.white, Anchor.TextCentreLeft, true);
			DesktopTheme.Text(row.Count.ToString(), bounds.CentreRight + Vector2.left * 0.5f, 0.42f, SandwiredUI.DimText, Anchor.TextCentreRight);
		}

		// lifted: the chip being dragged, drawn faded where it was taken from.
		static void DrawChip(Project project, string name, Vector2 topLeft, float width, bool hovered, bool lifted = false)
		{
			bool armed = name == armedChip && (project.controller.IsPlacingElements || dragPlacing);
			bool canAdd = project.ViewedChip.CanAddSubchip(name);
			bool pressed = name == pressedChip && InputHelper.IsMouseHeld(MouseButton.Left) && !dragging;
			if (hovered) infoChip = name;

			Color bg = lifted ? Color.Lerp(MobileTheme.CardCol, MobileTheme.PanelCol, 0.65f)
				: armed ? SandwiredUI.Accent : pressed ? ColHelper.MakeCol255(64, 71, 90) : hovered && canAdd ? ColHelper.MakeCol255(50, 56, 71) : MobileTheme.CardCol;
			UI.DrawRoundedPanel(topLeft, new Vector2(width, RowHeight), bg, Anchor.TopLeft);
			Bounds2D card = UI.PrevBounds;
			DrawChipFace(project, name, card, canAdd && !lifted, lifted ? SandwiredUI.DimText : canAdd ? Color.white : SandwiredUI.DimText);
		}

		// The chip's colour block and name inside a row.
		static void DrawChipFace(Project project, string name, Bounds2D card, bool bright, Color nameCol)
		{
			// A small block in the chip's own colour, as it looks on the board.
			const float swatchWidth = 0.9f;
			float swatchHeight = card.Height - 0.6f;
			if (project.chipLibrary.TryGetChipDescription(name, out ChipDescription description))
			{
				Color swatch = bright ? description.Colour : Color.Lerp(description.Colour, MobileTheme.CardCol, 0.6f);
				// An edge, so that dark chips (CLOCK, KEY, the pins) still show their block.
				const float edge = 0.08f;
				UI.DrawRoundedPanel(new Vector2(card.Left + 0.45f - edge, card.Centre.y), new Vector2(swatchWidth + edge * 2, swatchHeight + edge * 2), ColHelper.MakeCol255(92, 100, 122), Anchor.CentreLeft);
				UI.DrawRoundedPanel(new Vector2(card.Left + 0.45f, card.Centre.y), new Vector2(swatchWidth, swatchHeight), swatch, Anchor.CentreLeft);
			}

			float textLeft = card.Left + 0.45f + swatchWidth + 0.55f;
			DesktopTheme.Text(DesktopTheme.Fit(name, card.Right - textLeft - 0.4f, 0.5f, true), new Vector2(textLeft, card.Centre.y), 0.5f, nameCol, Anchor.TextCentreLeft, true);
			UI.OverridePreviousBounds(card);
		}

		// The chip being dragged within the panel or towards the bottom bar, under the mouse.
		// Drawn last, above the bars. Over the board the chip itself follows the mouse instead.
		public static void DrawDragGhost(Project project)
		{
			if (!dragging || dragPlacing || pressedChip == null || project == null) return;

			Vector2 mouse = UI.ScreenToUISpace(InputHelper.MousePos);
			float width = DesktopLayout.PartsPanelWidth - Pad * 2;
			Vector2 topLeft = mouse + pressOffset + new Vector2(0.35f, 0.25f);
			Vector2 size = new(width, RowHeight);

			// A soft shadow, then the row lifted off the list.
			UI.DrawRoundedPanel(topLeft + new Vector2(0.18f, -0.22f), size, new Color(0, 0, 0, 0.35f), Anchor.TopLeft);
			UI.DrawRoundedPanel(topLeft - Vector2.one * 0.06f + Vector2.up * 0.12f, size + Vector2.one * 0.12f, SandwiredUI.Accent, Anchor.TopLeft);
			UI.DrawRoundedPanel(topLeft, size, ColHelper.MakeCol255(50, 56, 71), Anchor.TopLeft);
			Bounds2D card = UI.PrevBounds;
			DrawChipFace(project, pressedChip, card, true, Color.white);

			if (!dragOverBar) PaintDropMarker();
			else
			{
				DesktopTheme.Text("STARRED", card.CentreRight + Vector2.left * 0.5f, 0.4f, SandwiredUI.Gold, Anchor.TextCentreRight, true);
			}
		}

		// What the chip under the mouse (or the one being placed) is and does, in full.
		static void DrawInfo(Project project, Rect area)
		{
			UI.DrawLine(new Vector2(area.xMin, area.yMax - 0.1f), new Vector2(area.xMax, area.yMax - 0.1f), 0.05f, MobileTheme.LineCol);
			string name = infoChip ?? (project.controller.IsPlacingElements || dragPlacing ? armedChip : dragging ? pressedChip : null);
			float left = area.xMin + 0.4f;
			float top = area.yMax - 0.55f;
			int charsPerLine = Mathf.Max(12, (int)((area.width - 0.8f) / Mathf.Max(0.01f, DesktopTheme.TextWidth("M", 0.4f))));

			if (name == null || !project.chipLibrary.TryGetChipDescription(name, out ChipDescription description))
			{
				if (!UiHints.Enabled) return;
				string hint = UI.LineBreakByCharCount("Point at a part to see what it does. Drag it onto the board, or click it and then the board.", charsPerLine - 1);
				DesktopTheme.Text(hint.TrimEnd('\n'), new Vector2(left, top), 0.4f, SandwiredUI.DimText, Anchor.TopLeft);
				UiHints.CloseButton(new Vector2(area.xMax - 1.6f, area.yMax - 0.2f), 1.5f);
				return;
			}

			DesktopTheme.Text(DesktopTheme.Fit(name, area.width - 0.8f, 0.48f, true), new Vector2(left, top - 0.3f), 0.48f, Color.white, Anchor.TextCentreLeft, true);
			bool canAdd = project.ViewedChip.CanAddSubchip(name);
			string about = canAdd ? MobilePalette.Describe(project, name) : ChipDescription.NameMatch(name, project.ActiveDevChipName) ? "open now: it cannot go inside itself" : "uses the open chip, so it cannot go inside it";
			string pins = $"{description.InputPins.Length} in, {description.OutputPins.Length} out";
			string text = string.IsNullOrEmpty(about) ? pins : UI.LineBreakByCharCount(about, charsPerLine).TrimEnd('\n') + "\n" + pins;
			DesktopTheme.Text(text, new Vector2(left, top - 0.95f), 0.4f, SandwiredUI.DimText, Anchor.TopLeft);
		}
	}
}
