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
	public static class ContextMenu
	{
		const int pad = 10;
		const string menuDividerString = "#--#";
		static string interactionContextName;
		static bool bottomBarItemIsCollection;
		static Vector2 mouseOpenMenuPos;

		static MenuEntry[] activeContextMenuEntries;
		static readonly MenuEntry dividerMenuEntry = new(menuDividerString, null, null);
		static bool wasMouseOverMenu;
		static string contextMenuHeader;
		static int openedFrame = -1;

		static readonly MenuEntry[] pinColEntries = ((PinColour[])Enum.GetValues(typeof(PinColour))).Select(col =>
			new MenuEntry(Format(Enum.GetName(typeof(PinColour), col)), () => SetCol(col), CanSetCol)
		).ToArray();


		static readonly MenuEntry deleteEntry = new(Format("DELETE"), Delete, CanDelete);
		static readonly MenuEntry openChipEntry = new(Format("OPEN"), OpenChip, CanOpenChip);
		static readonly MenuEntry labelChipEntry = new(Format("LABEL"), OpenChipLabelPopup, CanLabelChip);
		static readonly MenuEntry truthTableEntry = new(Format("TRUTH TABLE"), OpenTruthTable, IsCustomChip);
		static readonly MenuEntry exportEntry = new(Format("EXPORT"), OpenExport, IsCustomChip);
		static readonly MenuEntry toggleProbeEntry = new(Format("TOGGLE PROBE"), ToggleProbe, CanProbePin);
		static readonly MenuEntry breakpointEntry = new(Format("BREAKPOINT"), OpenBreakpoint, () => interactionContext is PinInstance);
		static readonly MenuEntry mirrorHorizontalEntry = new(Format("MIRROR H"), MirrorHorizontal, CanMirrorChip);
		static readonly MenuEntry mirrorVerticalEntry = new(Format("MIRROR V"), MirrorVertical, CanMirrorChip);

		static readonly MenuEntry[] entries_customSubchip =
		{
			new(Format("VIEW"), EnterViewMode, CanEnterViewMode),
			openChipEntry,
			truthTableEntry,
			exportEntry,
			labelChipEntry,
			mirrorHorizontalEntry,
			mirrorVerticalEntry,
			deleteEntry
		};

		static readonly MenuEntry[] entries_builtinSubchip =
		{
			labelChipEntry,
			mirrorHorizontalEntry,
			mirrorVerticalEntry,
			deleteEntry
		};

		static readonly MenuEntry[] entries_builtinLED = entries_builtinSubchip.Concat(new[] { dividerMenuEntry }).Concat(pinColEntries).ToArray();

		static readonly MenuEntry[] entries_builtinBus =
		{
			new(Format("FLIP"), FlipBus, CanFlipBus),
			labelChipEntry,
			deleteEntry
		};

		static readonly MenuEntry[] entries_builtinKeySubchip =
		{
			new(Format("REBIND"), OpenKeyBindMenu, CanEditCurrentChip),
			labelChipEntry,
			mirrorHorizontalEntry,
			mirrorVerticalEntry,
			deleteEntry
		};

		static readonly MenuEntry[] entries_builtinRomSubchip =
		{
			new(Format("EDIT"), OpenRomEditMenu, CanEditCurrentChip),
			labelChipEntry,
			mirrorHorizontalEntry,
			mirrorVerticalEntry,
			deleteEntry
		};

		static readonly MenuEntry[] entries_builtinPortChip =
		{
			new(Format("EDIT"), OpenPortEditMenu, CanEditCurrentChip),
			labelChipEntry,
			mirrorHorizontalEntry,
			mirrorVerticalEntry,
			deleteEntry
		};

		static readonly MenuEntry[] entries_builtinPulseChip =
		{
			new(Format("EDIT"), OpenPulseEditMenu, CanEditCurrentChip),
			labelChipEntry,
			mirrorHorizontalEntry,
			mirrorVerticalEntry,
			deleteEntry
		};


		static readonly MenuEntry[] entries_subChipOutput =
			new[] { toggleProbeEntry, breakpointEntry, dividerMenuEntry }.Concat(pinColEntries).ToArray();

		static readonly MenuEntry[] entries_inputDevPin = new[]
		{
			new(Format("EDIT"), OpenPinEditMenu, CanEditCurrentChip),
			new(Format("DELETE"), Delete, CanDelete),
			toggleProbeEntry,
			breakpointEntry,
			dividerMenuEntry
		}.Concat(pinColEntries).ToArray();

		static readonly MenuEntry[] entries_outputDevPin =
		{
			entries_inputDevPin[0],
			entries_inputDevPin[1],
			toggleProbeEntry,
			breakpointEntry
		};

		static readonly MenuEntry[] entries_wire =
		{
			new(Format("EDIT"), EditWire, CanEditWire),
			new(Format("DELETE"), Delete, CanDelete)
		};

		static readonly MenuEntry[] entries_bottomBarChip =
		{
			openChipEntry,
			truthTableEntry,
			exportEntry,
			new(Format("UN-STAR"), UnstarBottomBarEntry, () => true)
		};

		static readonly MenuEntry[] entries_collectionPopupChip =
		{
			openChipEntry,
			truthTableEntry,
			exportEntry
		};

		static readonly MenuEntry newCollectionEntry = new(Format("NEW COLLECTION"), OpenNewCollectionPopup, () => true);
		static readonly MenuEntry[] entries_bottomBarCollection =
		{
			newCollectionEntry,
			new(Format("UN-STAR"), UnstarBottomBarEntry, () => true)
		};
		static readonly MenuEntry[] entries_bottomBarBackground =
		{
			newCollectionEntry
		};

		public static bool IsOpen { get; private set; }
		public static IInteractable interactionContext { get; private set; }


		static string Format(string s)
		{
			s = char.ToUpper(s[0]) + s.Substring(1).ToLower();
			return s.PadRight(pad);
		}

		public static void Update()
		{
			bool inMenu = !(UIDrawer.ActiveMenu is UIDrawer.MenuType.None or UIDrawer.MenuType.BottomBarMenuPopup or UIDrawer.MenuType.ChipCustomization);
			if (inMenu)
			{
				CloseContextMenu();
			}
			else
			{
				HandleOpenMenuInput();

				// Draw
				if (IsOpen) DrawContextMenu(activeContextMenuEntries);

				// Close menu input (not on the press that opened it from a button)
				if ((InputHelper.IsMouseDownThisFrame(MouseButton.Left) && openedFrame != Time.frameCount) || KeyboardShortcuts.CancelShortcutTriggered)
				{
					CloseContextMenu();
				}
			}
		}

		static void HandleOpenMenuInput()
		{
			// Open menu input
			if (InputHelper.IsMouseDownThisFrame(MouseButton.Right) && !KeyboardShortcuts.CameraActionKeyHeld && !InteractionState.MouseIsOverUI)
			{
				if (PrepareContext(InteractionState.ElementUnderMouse, true, out string headerName))
				{
					SetContextMenuOpen(headerName);
				}
				else
				{
					CloseContextMenu();
				}
			}
		}

		// Makes the given element the menu's context and picks its entries. Returns false for
		// elements that have no menu.
		static bool PrepareContext(IInteractable hoverElement, bool selectElement, out string headerName)
		{
			headerName = string.Empty;

			bool inCustomizeMenu = UIDrawer.ActiveMenu == UIDrawer.MenuType.ChipCustomization;

			bool openSubChipContextMenu = hoverElement is SubChipInstance && !inCustomizeMenu;
			bool openDevPinContextMenu = (hoverElement is PinInstance pin && pin.parent is DevPinInstance) || hoverElement is DevPinInstance;
			bool openWireContextMenu = hoverElement is WireInstance;
			bool openSubchipOutputPinContextMenu = hoverElement is PinInstance pin2 && pin2.parent is SubChipInstance && pin2.IsSourcePin && !pin2.IsBusPin;

			if (openSubChipContextMenu || openDevPinContextMenu || openWireContextMenu || openSubchipOutputPinContextMenu)
			{
				interactionContextName = string.Empty;
				interactionContext = hoverElement;

				if (openSubChipContextMenu)
				{
					SubChipInstance subChip = (SubChipInstance)hoverElement;
					interactionContextName = subChip.Description.Name;

					if (subChip.ChipType == ChipType.Custom)
					{
						headerName = subChip.Description.Name;
						activeContextMenuEntries = entries_customSubchip;
					}
					else // builtin type
					{
						headerName = ChipTypeHelper.IsBusType(subChip.ChipType) ? "BUS" : subChip.Description.Name;
						if (subChip.ChipType is ChipType.Key) activeContextMenuEntries = entries_builtinKeySubchip;
						else if (ChipTypeHelper.IsRomType(subChip.ChipType)) activeContextMenuEntries = entries_builtinRomSubchip;
						else if (subChip.ChipType is ChipType.Port) activeContextMenuEntries = entries_builtinPortChip;
						else if (subChip.ChipType is ChipType.Pulse) activeContextMenuEntries = entries_builtinPulseChip;
						else if (ChipTypeHelper.IsBusType(subChip.ChipType)) activeContextMenuEntries = entries_builtinBus;
						else if (subChip.ChipType == ChipType.DisplayLED) activeContextMenuEntries = entries_builtinLED;
						else activeContextMenuEntries = entries_builtinSubchip;
					}

					if (selectElement) Project.ActiveProject.controller.Select(interactionContext as IMoveable, false);
				}
				else if (openDevPinContextMenu)
				{
					if (interactionContext is DevPinInstance devPinInstance) interactionContext = devPinInstance.Pin;

					PinInstance activePin = (PinInstance)interactionContext;
					headerName = CreatePinHeaderName(activePin.Name);
					interactionContextName = activePin.Name;
					if (selectElement) Project.ActiveProject.controller.Select(activePin.parent, false);
					activeContextMenuEntries = activePin.IsSourcePin ? entries_inputDevPin : entries_outputDevPin;
				}
				else if (openWireContextMenu)
				{
					WireInstance wire = (WireInstance)interactionContext;
					if (wire.IsBusWire) headerName = "BUS LINE";
					else headerName = CreateWireHeaderString(wire);

					activeContextMenuEntries = entries_wire;
				}
				else if (openSubchipOutputPinContextMenu)
				{
					PinInstance pinContext = (PinInstance)interactionContext;
					headerName = CreatePinHeaderName(pinContext.Name);
					activeContextMenuEntries = entries_subChipOutput;
				}

				return true;
			}

			return false;
		}

		// ---- Used by the touch interface's selection bar ----

		// The menu entries of an element, with it set as the context their actions apply to.
		public static bool TryGetEntriesFor(IInteractable element, out string header, out MenuEntry[] entries)
		{
			entries = null;
			if (!PrepareContext(element, false, out header)) return false;
			entries = activeContextMenuEntries;
			return true;
		}

		// Opens the full menu of an element at a point in UI space.
		public static void OpenFor(IInteractable element, Vector2 uiPos)
		{
			if (!PrepareContext(element, false, out string header)) return;
			contextMenuHeader = header.PadRight(pad);
			mouseOpenMenuPos = uiPos;
			IsOpen = true;
			openedFrame = Time.frameCount;
		}

		public static bool IsDivider(MenuEntry entry) => entry.Text == menuDividerString;

		public static bool IsColourEntry(MenuEntry entry) => Array.Exists(pinColEntries, e => e.Text == entry.Text);

		static string CreateWireHeaderString(WireInstance wire)
		{
			string pinName = wire.SourcePin.Name;
			if (string.IsNullOrWhiteSpace(pinName)) return "WIRE";

			return "WIRE: " + pinName;
		}

		static string CreatePinHeaderName(string pinName)
		{
			if (string.IsNullOrWhiteSpace(pinName)) return "PIN";

			return "PIN: " + pinName;
		}

		public static void OpenBottomBarContextMenu(string name, bool isCollection, bool isFromInsideCollection)
		{
			interactionContextName = name;
			bottomBarItemIsCollection = isCollection;
			interactionContext = null;
			SetContextMenuOpen(name);

			if (isCollection)
			{
				activeContextMenuEntries = entries_bottomBarCollection;
			}
			else
			{
				activeContextMenuEntries = isFromInsideCollection ? entries_collectionPopupChip : entries_bottomBarChip;
			}
		}

		public static void OpenBottomBarBackgroundContextMenu()
		{
			interactionContextName = null;
			bottomBarItemIsCollection = false;
			interactionContext = null;
			activeContextMenuEntries = entries_bottomBarBackground;
			SetContextMenuOpen("STARRED");
		}
		static void SetContextMenuOpen(string header)
		{
			mouseOpenMenuPos = UI.ScreenToUISpace(InputHelper.MousePos);
			contextMenuHeader = header.PadRight(pad);
			IsOpen = true;
		}


		static void DrawContextMenu(MenuEntry[] menuEntries)
		{
			Draw.StartLayer(Vector2.zero, 1, true);

			const float textOffsetX = 0.45f;
			float textOffset = MobileUI.IsActive ? 1.1f : textOffsetX;
			ButtonTheme theme = DrawSettings.ActiveUITheme.MenuPopupButtonTheme;
			ButtonTheme headerTheme = DrawSettings.ActiveUITheme.MenuPopupButtonTheme;
			headerTheme.buttonCols.inactive = ColHelper.MakeCol(0.18f);
			headerTheme.textCols.inactive = Color.white;

			// Wide enough for the longest entry; padding alone does not cover names past the pad length.
			float menuWidth = UI.CalculateTextSize(contextMenuHeader, theme.fontSize, theme.font).x + 1;
			foreach (MenuEntry entry in menuEntries)
			{
				menuWidth = Mathf.Max(menuWidth, UI.CalculateTextSize(entry.Text, theme.fontSize, theme.font).x + 1);
			}

			Draw.ID panelID = UI.ReservePanel();
			// Rows a finger can hit on a phone; the menu is kept inside the safe area so no
			// entry ends up under a notch or off screen.
			bool mobile = MobileUI.IsActive;
			Rect area = new(0, 0, UI.Width, UI.Height);
			Vector2 buttonSize = new(menuWidth, 2);
			Vector2 pos = mouseOpenMenuPos;
			if (mobile)
			{
				// Inside the board area, clear of the top bar and the parts panel; rows shrink only
				// when a long menu would not fit otherwise.
				Rect canvas = MobileUI.CanvasRectUI;
				area = Rect.MinMaxRect(canvas.xMin + 0.5f, canvas.yMin + 0.5f, canvas.xMax - 0.5f, Mathf.Max(canvas.yMin + 10f, canvas.yMax - 0.5f));
				buttonSize.y = Mathf.Clamp((area.height - 1f) / (menuEntries.Length + 1), 2.6f, 4f);
				menuWidth = Mathf.Max(menuWidth + 1.5f, 22f);
				buttonSize.x = menuWidth;
				// Open beside the finger rather than under it.
				pos.x += 2.5f;
			}

			if (pos.x + menuWidth > area.xMax)
			{
				// No room on the right: on a phone, open to the left of the finger instead.
				pos.x = mobile ? Mathf.Min(area.xMax, mouseOpenMenuPos.x - 2.5f) - menuWidth : area.xMax - menuWidth;
			}
			pos.x = Mathf.Max(pos.x, area.xMin);

			bool expandDown = pos.y >= UI.Height * 0.35f;
			if (mobile)
			{
				float menuHeight = (menuEntries.Length + 1) * buttonSize.y + 1f;
				pos.y = expandDown ? Mathf.Clamp(pos.y, area.yMin + menuHeight, area.yMax) : Mathf.Clamp(pos.y, area.yMin, area.yMax - menuHeight);
			}
			float dirY = expandDown ? -1 : 1;
			Anchor anchor = expandDown ? Anchor.TopLeft : Anchor.BottomLeft;

			using (UI.BeginBoundsScope(true))
			{
				for (int i = 0; i < menuEntries.Length; i++)
				{
					int index = expandDown ? i : menuEntries.Length - i - 1;
					MenuEntry entry = menuEntries[index];

					if (index == 0 && expandDown) DrawHeader();

					if (entry.Text == menuDividerString)
					{
						pos.y += 0.5f * dirY;
						UI.DrawPanel(pos, new Vector2(menuWidth, 0.12f), SandwiredUI.Accent * 0.7f, Anchor.CentreLeft);
						pos.y += 0.5f * dirY;
					}
					else
					{
						string text = mobile ? entry.Text.ToUpperInvariant() : entry.Text;
						if (UI.Button(text, theme, pos, buttonSize, entry.IsEnabled(), false, false, anchor, true, textOffset))
						{
							entry.OnPress();
						}

						pos.y += buttonSize.y * dirY;
					}

					if (index == 0 && !expandDown) DrawHeader();
				}

				Bounds2D bounds = UI.GetCurrentBoundsScope();
				Vector2 menuSize = new(menuWidth, bounds.Height);
				// A card in the app's own style.
				UI.ModifyPanel(panelID, bounds.Centre, menuSize + Vector2.one * 0.3f, SandwiredUI.SurfaceRaised);
				SandwiredUI.DrawFrame(Bounds2D.CreateFromCentreAndSize(bounds.Centre, menuSize + Vector2.one * 0.3f));
			}

			wasMouseOverMenu = UI.MouseInsideBounds(UI.PrevBounds);

			void DrawHeader()
			{
				if (mobile)
				{
					// The chip, pin or wire the menu belongs to, as a title rather than a disabled row.
					UI.DrawPanel(pos, buttonSize, SandwiredUI.Surface, anchor);
					UI.DrawText(contextMenuHeader.Trim().ToUpperInvariant(), DrawSettings.ActiveUITheme.FontBold, theme.fontSize * 0.9f,
						UI.PrevBounds.CentreLeft + Vector2.right * textOffset, Anchor.TextCentreLeft, SandwiredUI.Accent);
				}
				else
				{
					UI.Button(contextMenuHeader, headerTheme, pos, buttonSize, false, false, false, anchor, true, textOffset);
				}
				pos.y += buttonSize.y * dirY;
			}
		}

		static bool IsCustomChip() => !Project.ActiveProject.chipLibrary.IsBuiltinChip(interactionContextName);
		static bool CanEnterViewMode() => IsCustomChip();
		static bool CanLabelChip() => Project.ActiveProject.CanEditViewedChip;
		static void EnterViewMode() => Project.ActiveProject.EnterViewMode(interactionContext as SubChipInstance);

		static bool CanDelete() => Project.ActiveProject.CanEditViewedChip;
		static bool CanFlipBus() => Project.ActiveProject.CanEditViewedChip;

		static bool CanMirrorChip() =>
			Project.ActiveProject.CanEditViewedChip &&
			interactionContext is SubChipInstance subchip &&
			!subchip.IsBus;

		static void MirrorHorizontal()
		{
			if (interactionContext is SubChipInstance subchip)
			{
				Project.ActiveProject.controller.MirrorSubChips(new[] { subchip }, true);
			}
		}

		static void MirrorVertical()
		{
			if (interactionContext is SubChipInstance subchip)
			{
				Project.ActiveProject.controller.MirrorSubChips(new[] { subchip }, false);
			}
		}


		static bool CanProbePin()
		{
			return TryGetContextSimPin(out _);
		}

		static void ToggleProbe()
		{
			if (!(interactionContext is PinInstance pin)) return;
			if (!TryGetContextSimPin(out SimPin simPin)) return;

			if (SimulationWaveformRecorder.TryGetProbeId(simPin, out int existingId))
			{
				SimulationWaveformRecorder.RemoveProbe(existingId);
				return;
			}

			string ownerName = pin.parent switch
			{
				SubChipInstance subchip => subchip.Description?.Name ?? "CHIP",
				DevPinInstance => "I/O",
				_ => "PIN"
			};

			string pinName = string.IsNullOrWhiteSpace(pin.Name)
				? $"PIN {simPin.ID}"
				: pin.Name;

			SimulationWaveformRecorder.AddProbe($"{ownerName}: {pinName}", simPin);
			SimulationWaveformRecorder.Enabled = true;
		}

		static bool TryGetContextSimPin(out SimPin simPin)
		{
			simPin = null;
			if (!(interactionContext is PinInstance pin)) return false;

			try
			{
				SimChip viewedSimChip = Project.ActiveProject?.ViewedChip?.SimChip;
				if (viewedSimChip == null) return false;

				simPin = viewedSimChip.GetSimPinFromAddress(pin.Address);
				return simPin != null;
			}
			catch
			{
				// The editor and simulation thread can briefly disagree during a live
				// structural edit. In that case simply disable probing for this menu open.
				simPin = null;
				return false;
			}
		}

		static bool CanSetCol()
		{
			if (!Project.ActiveProject.CanEditViewedChip || UIDrawer.ActiveMenu == UIDrawer.MenuType.ChipCustomization) return false;
			if (interactionContext is PinInstance pin) return pin.IsSourcePin;
			if (interactionContext is SubChipInstance subchip) return subchip.ChipType == ChipType.DisplayLED;

			return false;
		}

		static void FlipBus()
		{
			((SubChipInstance)interactionContext).FlipBus();
		}

		static void SetCol(PinColour col)
		{
			if (interactionContext is PinInstance pin)
			{
				pin.Colour = col;
			}
			else if (interactionContext is SubChipInstance subchip)
			{
				Project.ActiveProject.NotifyLEDColourChanged(subchip, (uint)col);
			}
			
		}

		static void OpenNewCollectionPopup()
		{
			UIDrawer.SetActiveMenu(UIDrawer.MenuType.CollectionNamePopup);
		}
		static void OpenChipLabelPopup()
		{
			UIDrawer.SetActiveMenu(UIDrawer.MenuType.ChipLabelPopup);
		}

		public static void EditWire()
		{
			Project.ActiveProject.controller.EnterWireEditMode((WireInstance)interactionContext);
		}

		static void Delete()
		{
			if (interactionContext is IMoveable moveable)
			{
				Project.ActiveProject.controller.Delete(moveable);
			}
			else if (interactionContext is WireInstance wire)
			{
				Project.ActiveProject.controller.DeleteWire(wire);
			}
			else if (interactionContext is PinInstance pin)
			{
				Project.ActiveProject.controller.Delete(pin.parent);
			}
		}

		static void OpenKeyBindMenu()
		{
			UIDrawer.SetActiveMenu(UIDrawer.MenuType.RebindKeyChip);
		}

		static void OpenRomEditMenu() => UIDrawer.SetActiveMenu(UIDrawer.MenuType.RomEdit);

		static void OpenPortEditMenu() => UIDrawer.SetActiveMenu(UIDrawer.MenuType.PortEdit);
		static void OpenPulseEditMenu() => UIDrawer.SetActiveMenu(UIDrawer.MenuType.PulseEdit);

		static bool CanEditCurrentChip() => Project.ActiveProject.CanEditViewedChip;

		static bool CanEditWire() => CanEditCurrentChip();

		static void OpenPinEditMenu()
		{
			PinEditMenu.SetTargetPin((DevPinInstance)((PinInstance)interactionContext).parent);
			UIDrawer.SetActiveMenu(UIDrawer.MenuType.PinRename);
		}

		static void OpenChip()
		{
			Project project = Project.ActiveProject;
			string chipToOpenName = interactionContextName;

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
					project.LoadDevChipOrCreateNewIfDoesntExist(chipToOpenName);
				}
			}
		}

		static bool CanOpenChip() => IsCustomChip() && CanEditCurrentChip();

		static void OpenTruthTable() => TruthTableMenu.Open(interactionContextName);
		static void OpenExport() => ExportMenu.Open(interactionContextName);
		static void OpenBreakpoint() => BreakpointMenu.Open(interactionContext as PinInstance);

		public static void Reset()
		{
			CloseContextMenu();
		}

		public static void CloseContextMenu()
		{
			IsOpen = false;
		}

		public static bool HasFocus() => IsOpen && wasMouseOverMenu;

		public static void UnstarBottomBarEntry()
		{
			Project.ActiveProject.SetStarred(interactionContextName, false, bottomBarItemIsCollection, true);
		}

		public readonly struct MenuEntry
		{
			public readonly string Text;
			public readonly Action OnPress;
			public readonly Func<bool> IsEnabled;

			public MenuEntry(string text, Action onPress, Func<bool> isEnabled)
			{
				Text = text;
				OnPress = onPress;
				IsEnabled = isEnabled;
			}
		}
	}
}