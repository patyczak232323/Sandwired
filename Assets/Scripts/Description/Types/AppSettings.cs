using System;
using System.Collections.Generic;
using UnityEngine;

namespace DLS.Description
{
	public enum ShortcutAction
	{
		MainMenuNewProject,
		MainMenuOpenProject,
		MainMenuSettings,
		MainMenuQuit,
		Save,
		ChipLibrary,
		Preferences,
		CreateNewChip,
		QuitToMainMenu,
		Search,
		Duplicate,
		ToggleGrid,
		ResetCamera,
		Undo,
		Redo,
		SimulationNextStep,
		SimulationPause,
		MirrorHorizontal,
		MirrorVertical,
		// New actions go at the end: saved settings store the number.
		SelectAll,
		Copy,
		Cut,
		Paste,
		RedoAlternative,
		CommandPalette,
		ShortcutsHelp,
		TogglePartsPanel,
		ToggleInspector
	}

	public struct ShortcutBinding
	{
		public ShortcutAction Action;
		public KeyCode Key;
		public bool Ctrl;
		public bool Shift;
		public bool Alt;

		public ShortcutBinding(ShortcutAction action, KeyCode key, bool ctrl = false, bool shift = false, bool alt = false)
		{
			Action = action;
			Key = key;
			Ctrl = ctrl;
			Shift = shift;
			Alt = alt;
		}

		public bool IsBound => Key != KeyCode.None;

		public bool SameCombination(ShortcutBinding other) =>
			Key == other.Key && Ctrl == other.Ctrl && Shift == other.Shift && Alt == other.Alt;

		public string ToDisplayString()
		{
			if (!IsBound) return "UNBOUND";

			string result = string.Empty;
			if (Ctrl) result += "Ctrl+";
			if (Shift) result += "Shift+";
			if (Alt) result += "Alt+";
			return result + FormatKey(Key);
		}

		static string FormatKey(KeyCode key)
		{
			return key switch
			{
				KeyCode.Space => "Space",
				KeyCode.Return => "Enter",
				KeyCode.KeypadEnter => "Numpad Enter",
				KeyCode.Backspace => "Backspace",
				KeyCode.Delete => "Delete",
				KeyCode.UpArrow => "Up",
				KeyCode.DownArrow => "Down",
				KeyCode.LeftArrow => "Left",
				KeyCode.RightArrow => "Right",
				_ => key.ToString()
			};
		}
	}

	public struct AppSettings
	{
		public int ResolutionX;
		public int ResolutionY;
		public FullScreenMode fullscreenMode;
		public bool VSyncEnabled;

		// Experimental: keep the circuit's shapes in a GPU buffer instead of rebuilding them every frame.
		public bool GpuRendering;

		// Experimental: the graphics card that simulates circuits; empty for the processor.
		public string GpuSimulationDevice;

		// How it does (GpuMode).
		public int GpuSimulationMode;

		// The language of the interface (Language.Choice); 0 is the computer's.
		public int Language;

		// Larger text in the bars, panels and menus.
		public bool LargeText;

		// Player hints, tips and tooltips are hidden (dismissed like adverts).
		public bool DisableHints;
		public ShortcutBinding[] KeyBindings;

		// Example projects that came with Sandwired and were already copied into the projects
		// folder, so a deleted example does not come back.
		public string[] InstalledBundledProjects;

		// Sandwired asks GitHub for a newer release when it starts, unless this is set.
		public bool DisableUpdateCheck;

		// Copies of the open project made in the background. On unless turned off.
		public bool AutoBackupsDisabled;

		// Minutes between automatic backups (0: not set yet, so the default).
		public int BackupIntervalMinutes;

		// The clock speed every project runs at unless it has its own (SimulationSpeed).
		// 0 means not set yet: the default.
		public double SimClockHz;
		public bool SimClockMax;

		public static AppSettings Default() =>
			new()
			{
				ResolutionX = 1920,
				ResolutionY = 1080,
				fullscreenMode = FullScreenMode.FullScreenWindow,
				VSyncEnabled = true,
				BackupIntervalMinutes = DefaultBackupIntervalMinutes,
				KeyBindings = CreateDefaultKeyBindings()
			};

		public static AppSettings Normalize(AppSettings settings)
		{
			ShortcutBinding[] defaults = CreateDefaultKeyBindings();
			List<ShortcutBinding> normalized = new(defaults.Length);

			for (int i = 0; i < defaults.Length; i++)
			{
				ShortcutBinding fallback = defaults[i];
				ShortcutBinding binding = fallback;
				if (settings.KeyBindings != null)
				{
					for (int j = 0; j < settings.KeyBindings.Length; j++)
					{
						if (settings.KeyBindings[j].Action == fallback.Action)
						{
							binding = settings.KeyBindings[j];
							break;
						}
					}
				}
				normalized.Add(binding);
			}

			// An action added in a newer version starts unbound if its default combination is
			// already taken by a binding the user chose, so one key press never runs two actions.
			if (settings.KeyBindings != null)
			{
				for (int i = 0; i < normalized.Count; i++)
				{
					if (!normalized[i].IsBound || ContainsAction(settings.KeyBindings, normalized[i].Action)) continue;

					for (int j = 0; j < normalized.Count; j++)
					{
						if (i == j || !ContainsAction(settings.KeyBindings, normalized[j].Action)) continue;
						if (!SameShortcutContext(normalized[i].Action, normalized[j].Action) || !normalized[i].SameCombination(normalized[j])) continue;

						normalized[i] = new ShortcutBinding(normalized[i].Action, KeyCode.None);
						break;
					}
				}
			}

			settings.KeyBindings = normalized.ToArray();

			// Settings edited by hand, or from a damaged file: a window must have a size and a mode.
			if (settings.ResolutionX < MinWindowWidth || settings.ResolutionY < MinWindowHeight)
			{
				settings.ResolutionX = 1920;
				settings.ResolutionY = 1080;
			}

			if (!Enum.IsDefined(typeof(FullScreenMode), settings.fullscreenMode)) settings.fullscreenMode = FullScreenMode.FullScreenWindow;
			if (settings.Language is < 0 or > 2) settings.Language = 0;
			if (!IsValidBackupInterval(settings.BackupIntervalMinutes)) settings.BackupIntervalMinutes = DefaultBackupIntervalMinutes;
			return settings;
		}

		public const int MinWindowWidth = 640;
		public const int MinWindowHeight = 360;

		public const int DefaultBackupIntervalMinutes = 15;
		public static readonly int[] BackupIntervalMinutesOptions = { 5, 10, 15, 30, 60 };
		public static bool IsValidBackupInterval(int minutes) => Array.IndexOf(BackupIntervalMinutesOptions, minutes) >= 0;

		// A window size that fits on a screen of the given size: a window chosen on a bigger screen,
		// or bigger than this one, is made smaller, keeping its shape, so its edges can be reached.
		// A screen size of 0 (not known) leaves the size as it is.
		public static (int width, int height) WindowSizeThatFits(int width, int height, int screenWidth, int screenHeight)
		{
			if (screenWidth <= 0 || screenHeight <= 0) return (width, height);
			// Room for the title bar and the task bar.
			float roomX = screenWidth * 0.95f, roomY = screenHeight * 0.9f;
			if (width <= roomX && height <= roomY) return (width, height);

			float scale = Math.Min(roomX / width, roomY / height);
			return (Math.Max(MinWindowWidth, (int)(width * scale)), Math.Max(MinWindowHeight, (int)(height * scale)));
		}

		static bool ContainsAction(ShortcutBinding[] bindings, ShortcutAction action)
		{
			for (int i = 0; i < bindings.Length; i++)
			{
				if (bindings[i].Action == action) return true;
			}

			return false;
		}

		public ShortcutBinding GetBinding(ShortcutAction action)
		{
			if (KeyBindings != null)
			{
				for (int i = 0; i < KeyBindings.Length; i++)
				{
					if (KeyBindings[i].Action == action) return KeyBindings[i];
				}
			}

			ShortcutBinding[] defaults = CreateDefaultKeyBindings();
			for (int i = 0; i < defaults.Length; i++)
			{
				if (defaults[i].Action == action) return defaults[i];
			}
			return new ShortcutBinding(action, KeyCode.None);
		}

		public void SetBinding(ShortcutAction action, ShortcutBinding binding)
		{
			this = Normalize(this);
			binding.Action = action;

			// A command combination belongs to one action at a time.
			if (binding.IsBound)
			{
				for (int i = 0; i < KeyBindings.Length; i++)
				{
					if (KeyBindings[i].Action != action && SameShortcutContext(KeyBindings[i].Action, action) && KeyBindings[i].SameCombination(binding))
					{
						ShortcutBinding cleared = KeyBindings[i];
						cleared.Key = KeyCode.None;
						cleared.Ctrl = false;
						cleared.Shift = false;
						cleared.Alt = false;
						KeyBindings[i] = cleared;
					}
				}
			}

			for (int i = 0; i < KeyBindings.Length; i++)
			{
				if (KeyBindings[i].Action == action)
				{
					KeyBindings[i] = binding;
					return;
				}
			}
		}

		public void ResetKeyBindings() => KeyBindings = CreateDefaultKeyBindings();

		static bool SameShortcutContext(ShortcutAction a, ShortcutAction b)
		{
			bool aMainMenu = a is ShortcutAction.MainMenuNewProject or ShortcutAction.MainMenuOpenProject or ShortcutAction.MainMenuSettings or ShortcutAction.MainMenuQuit;
			bool bMainMenu = b is ShortcutAction.MainMenuNewProject or ShortcutAction.MainMenuOpenProject or ShortcutAction.MainMenuSettings or ShortcutAction.MainMenuQuit;
			return aMainMenu == bMainMenu;
		}


		public static ShortcutBinding[] CreateDefaultKeyBindings() =>
			new[]
			{
				new ShortcutBinding(ShortcutAction.MainMenuNewProject, KeyCode.N, ctrl: true),
				new ShortcutBinding(ShortcutAction.MainMenuOpenProject, KeyCode.O, ctrl: true),
				new ShortcutBinding(ShortcutAction.MainMenuSettings, KeyCode.S, ctrl: true),
				new ShortcutBinding(ShortcutAction.MainMenuQuit, KeyCode.Q, ctrl: true),

				new ShortcutBinding(ShortcutAction.Save, KeyCode.S, ctrl: true),
				new ShortcutBinding(ShortcutAction.ChipLibrary, KeyCode.L, ctrl: true),
				new ShortcutBinding(ShortcutAction.Preferences, KeyCode.P, ctrl: true),
				new ShortcutBinding(ShortcutAction.CreateNewChip, KeyCode.N, ctrl: true),
				new ShortcutBinding(ShortcutAction.QuitToMainMenu, KeyCode.Q, ctrl: true),
				new ShortcutBinding(ShortcutAction.Search, KeyCode.F, ctrl: true),

				new ShortcutBinding(ShortcutAction.Duplicate, KeyCode.D, shift: true),
				new ShortcutBinding(ShortcutAction.ToggleGrid, KeyCode.G, ctrl: true),
				new ShortcutBinding(ShortcutAction.ResetCamera, KeyCode.R, ctrl: true),
				new ShortcutBinding(ShortcutAction.Undo, KeyCode.Z, ctrl: true),
				new ShortcutBinding(ShortcutAction.Redo, KeyCode.Z, ctrl: true, shift: true),
				new ShortcutBinding(ShortcutAction.SimulationNextStep, KeyCode.Space),
				new ShortcutBinding(ShortcutAction.SimulationPause, KeyCode.Space, ctrl: true),
				new ShortcutBinding(ShortcutAction.MirrorHorizontal, KeyCode.H),
				new ShortcutBinding(ShortcutAction.MirrorVertical, KeyCode.V),
				new ShortcutBinding(ShortcutAction.SelectAll, KeyCode.A, ctrl: true),
				new ShortcutBinding(ShortcutAction.Copy, KeyCode.C, ctrl: true),
				new ShortcutBinding(ShortcutAction.Cut, KeyCode.X, ctrl: true),
				new ShortcutBinding(ShortcutAction.Paste, KeyCode.V, ctrl: true),
				new ShortcutBinding(ShortcutAction.RedoAlternative, KeyCode.Y, ctrl: true),
				new ShortcutBinding(ShortcutAction.CommandPalette, KeyCode.K, ctrl: true),
				new ShortcutBinding(ShortcutAction.ShortcutsHelp, KeyCode.F1),
				new ShortcutBinding(ShortcutAction.TogglePartsPanel, KeyCode.B, ctrl: true),
				new ShortcutBinding(ShortcutAction.ToggleInspector, KeyCode.I, ctrl: true)
			};
	}
}
