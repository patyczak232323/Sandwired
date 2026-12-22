using System;
using System.Globalization;
using DLS.Description;
using DLS.SaveSystem;
using UnityEngine;

namespace DLS.Game
{
	// Keeps a copy of the chip being edited while it has unsaved changes, and offers it when the
	// project is opened after the game ended without saving: a crash, a power cut, or a phone that
	// closed the game in the background. Never saves the chip itself; that is up to the player.
	public static class Autosave
	{
		const float IntervalSeconds = 15;

		static Project project; // whose copy is kept up to date; null while none is, or while asking
		static int savedFingerprint;
		static bool hasCopy;
		static float nextTime;

		// ---- Opening and leaving a project ----

		// Returns the unsaved changes left from last time, to be restored or discarded before a new
		// copy may take their place.
		public static RecoveryFile OnProjectOpened(Project opened)
		{
			project = null;
			hasCopy = false;
			RecoveryFile found = null;
			Try(() =>
			{
				string name = opened.description.ProjectName;
				if (!RecoveryFile.Exists(name)) return;
				found = RecoveryFile.Read(name);
				if (found != null && !opened.WouldChange(found)) found = null; // it was saved after all
				if (found == null) RecoveryFile.Delete(name);
			});

			if (found == null) Begin(opened);
			return found;
		}

		public static void Restore(Project opened, RecoveryFile found)
		{
			bool restored = false;
			Try(() =>
			{
				opened.OpenUnsavedChip(found);
				restored = true;
			});

			Begin(opened);
			hasCopy = restored;
			// A copy that can't be opened stays until there is something new to keep.
		}

		public static void Discard(Project opened)
		{
			Begin(opened);
			hasCopy = true;
			Clear();
		}

		static void Begin(Project opened)
		{
			project = opened;
			nextTime = Time.unscaledTime + IntervalSeconds;
			savedFingerprint = 0;
		}

		// The chip was saved, or left without saving it. Not called when the game is ended from
		// outside, so then the copy stays.
		public static void Clear()
		{
			if (project == null || !hasCopy) return;
			hasCopy = false;
			savedFingerprint = 0;
			Try(() => RecoveryFile.Delete(project.description.ProjectName));
		}

		public static void OnProjectClosed()
		{
			Clear();
			project = null;
		}

		// ---- While editing ----

		public static void Update()
		{
			if (project == null || Time.unscaledTime < nextTime) return;
			nextTime = Time.unscaledTime + IntervalSeconds;
			SaveNow();
		}

		// Also when the game goes to the background: a phone may end it there without a word.
		public static void SaveNow()
		{
			// Halfway through a drag the circuit is not in a state worth keeping.
			if (project?.EditedChip == null || project.controller.IsPlacingOrMovingElementOrCreatingWire) return;

			Try(() =>
			{
				int fingerprint = project.EditedChipFingerprint();
				if (hasCopy && fingerprint == savedFingerprint) return;
				if (!project.ActiveChipHasUnsavedChanges())
				{
					Clear();
					return;
				}

				DevChipInstance chip = project.EditedChip;
				RecoveryFile.Write(project.description.ProjectName, DescriptionCreator.CreateChipDescription(chip), chip.LastSavedDescription?.Name, DateTime.Now);
				hasCopy = true;
				savedFingerprint = fingerprint;
			});
		}

		public static string DescribeTime(DateTime time, DateTime now) =>
			time.ToString(time.Date == now.Date ? "HH:mm" : "yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture);

		// Trouble with the copy (a full disk) must never get in the way of the player's work.
		static void Try(Action action)
		{
			try
			{
				action();
			}
			catch (Exception e)
			{
				Debug.LogWarning("Autosave: " + e);
			}
		}
	}
}
