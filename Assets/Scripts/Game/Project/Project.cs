using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Threading;
using DLS.Description;
using DLS.Graphics;
using DLS.SaveSystem;
using DLS.Simulation;
using Seb.Helpers;
using UnityEngine;
using Debug = UnityEngine.Debug;

namespace DLS.Game
{
	public class Project
	{
		public enum SaveMode
		{
			Normal,
			Rename,
			SaveAs
		}

		public static Project ActiveProject;
		public readonly ChipLibrary chipLibrary;

		public ChipInteractionController controller;
		public ProjectDescription description;

		// What had to be taken out of its chips for the project to open.
		public List<ProjectRepair.Removed> repairs = new();

		// ---- Display state ----
		public bool ShowGrid => description.Prefs_GridDisplayMode == 1;
		public bool PinNameDisplayIsTabToggledOn;

		// ---- Chip view / edit state ----
		// At the bottom of the stack is the chip that currently is being edited. 
		// If chips are entered in view mode, they will be placed above on the stack.
		public readonly Stack<DevChipInstance> chipViewStack = new();

		SimChip ViewedSimChip => ViewedChip.SimChip;

		// The chip currently in view. This chip may be in view-only mode.
		// Kept beside the stack because the simulation thread reads it while the stack changes.
		public DevChipInstance ViewedChip => viewedChip;
		volatile DevChipInstance viewedChip;
		public bool CanEditViewedChip => chipViewStack.Count == 1;
		public string ActiveDevChipName => ViewedChip.ChipName;

		public bool ChipHasBeenSavedBefore => ViewedChip.LastSavedDescription != null;

		// String representation of the viewed chips stack for display purposes
		public string viewedChipsString = string.Empty;

		// The chip currently being edited. (This is not necessarily the currently viewed chip)
		DevChipInstance editModeChip;
		public DevChipInstance EditedChip => editModeChip;
		public readonly ProgramFiles programFiles;
		public AudioState audioState;

		// ---- Simulation settings and state ----
		static readonly bool debug_logSimTime = false;
		static readonly bool debug_runSimMainThread = false;

#if UNITY_WEBGL && !UNITY_EDITOR
		// Browsers cannot run managed threads, so the simulation runs inside each frame.
		static readonly bool runSimOnMainThread = true;
#else
		static readonly bool runSimOnMainThread = debug_runSimMainThread;
#endif
		// Main-thread simulation stops a frame's steps after this long to keep the UI responsive.
		const double MainThreadSimBudgetMs = 10;
		double mainThreadTickDebt;
		public const float SimulationPerformanceTimeWindowSec = 1.5f;

		enum ReplayControlCommand
		{
			None,
			StartRecording,
			StopRecording,
			ReplayLatest
		}

		volatile bool simThreadActive;
		// Set by the simulation thread when it keeps failing on the circuit as it is.
		volatile bool simulationRebuildNeeded;

		// The simulation engine keeps its state in static fields, so a previous project's
		// thread must have finished before a new project's thread starts using it.
		static Project simThreadOwner;
		static Thread runningSimThread;
		const int PreviousSimThreadJoinTimeoutMs = 5000;
		public volatile bool advanceSingleSimStep;
		// Set by the simulation thread when a breakpoint pauses the sim; cleared on resume.
		public volatile string lastBreakpointHit;

		readonly object replayControlLock = new();
		ReplayControlCommand pendingReplayCommand;
		int pendingReplayFrameLimit = 5000;
		SimulationReplayRecording latestReplayRecording;
		SimulationReplayResult latestReplayResult;
		string replayStatus = "Idle";
		public int simPausedSingleStepCounter;
		volatile int mainThreadFrameCount;
		volatile DevPinInstance[] inputPins = Array.Empty<DevPinInstance>();
		public int targetTicksPerSecond => Mathf.Max(1, description.Prefs_SimTargetStepsPerSecond);
		public int stepsPerClockTransition => Mathf.Max(1, description.Prefs_SimStepsPerClockTick);
		public bool simPaused => description.Prefs_SimPaused;
		public double simAvgTicksPerSec { get; private set; }
		public SimChip rootSimChip => editModeChip.SimChip;

		public bool ReplayRecordingActive => SimulationReplayRecorder.Enabled;
		public bool ReplayCommandPending
		{
			get
			{
				lock (replayControlLock) return pendingReplayCommand != ReplayControlCommand.None;
			}
		}
		public bool HasReplayRecording
		{
			get
			{
				lock (replayControlLock) return latestReplayRecording != null && latestReplayRecording.FrameCount > 0;
			}
		}
		public int ReplayRecordedFrames
		{
			get
			{
				lock (replayControlLock)
				{
					if (SimulationReplayRecorder.Enabled) return SimulationReplayRecorder.RecordedFrameCount;
					return latestReplayRecording?.FrameCount ?? 0;
				}
			}
		}
		public string ReplayStatus
		{
			get
			{
				lock (replayControlLock) return replayStatus;
			}
		}
		public SimulationReplayResult LatestReplayResult
		{
			get
			{
				lock (replayControlLock) return latestReplayResult;
			}
		}

		public Project(ProjectDescription description, ChipLibrary chipLibrary)
		{
			ActiveProject = this;
			this.description = description;
			this.chipLibrary = chipLibrary;
			programFiles = new ProgramFiles(this);
			SearchPopup.ClearRecentChips();
		}

		// A phone has no keyboard, so a finger held on a KEY chip presses that chip's key.
		char FindKeyChipUnderHeldPointer()
		{
			if (!InputHelper.IsMouseHeld(MouseButton.Left) || InteractionState.MouseIsOverUI) return '\0';

			foreach (SubChipInstance subChip in ViewedChip.GetSubchips())
			{
				if (subChip.ChipType == ChipType.Key && InputHelper.MouseInsideBounds_World(subChip.Position, subChip.Size))
				{
					return (char)subChip.InternalData[0];
				}
			}

			return '\0';
		}

		public void Update()
		{
			if (simulationRebuildNeeded) RebuildFailedSimulation();
			HandleProjectInput();

			if (UIDrawer.ActiveMenu is UIDrawer.MenuType.None or UIDrawer.MenuType.BottomBarMenuPopup)
			{
				controller.Update();
			}

			if (UIDrawer.ActiveMenu == UIDrawer.MenuType.None)
			{
				// A key held on the touch key pad, else a KEY chip under the finger.
				char touchKey = MobileUI.IsActive ? MobileKeyPad.HeldKey : '\0';
				if (touchKey == '\0' && MobileUI.IsActive) touchKey = FindKeyChipUnderHeldPointer();
				SimKeyboardHelper.TouchHeldKey = touchKey;
				SandwiredEngine.UpdateKeyboardInputFromMainThread();
			}

			programFiles.Update();
			inputPins = editModeChip.GetInputPins();
			mainThreadFrameCount++;
			Autosave.Update();

			if (runSimOnMainThread)
			{
				RunMainThreadSimulationFrame();
			}
		}

		public void StartSimulation()
		{
			// Populate editor inputs before the simulation thread can execute its
			// first tick. Previously the thread started with an empty array and only
			// received the real pins from the first main-thread Update().
			inputPins = editModeChip?.GetInputPins() ?? Array.Empty<DevPinInstance>();

			if (runSimOnMainThread)
			{
				Debug.Log("Simulation will run on main thread");
				return;
			}

			StopPreviousSimulationThread();

			simThreadActive = true;
			Thread simThread = new(SimThread)
			{
				Priority = System.Threading.ThreadPriority.Highest,
				Name = "DLS_SimThread",
				IsBackground = true
			};
			simThreadOwner = this;
			runningSimThread = simThread;
			simThread.Start();
		}

		internal static void StopPreviousSimulationThread()
		{
			Thread previousThread = runningSimThread;
			if (previousThread == null) return;

			if (simThreadOwner != null) simThreadOwner.simThreadActive = false;
			if (previousThread.IsAlive && !previousThread.Join(PreviousSimThreadJoinTimeoutMs))
			{
				Debug.LogWarning("Previous simulation thread did not stop in time.");
			}

			simThreadOwner = null;
			runningSimThread = null;
		}

		public void EnterViewMode(SubChipInstance subchip)
		{
			if (chipLibrary.TryGetChipDescription(subchip.Description.Name, out ChipDescription description))
			{
				SimChip simChipToView = ViewedChip.SimChip.GetSubChipFromID(subchip.ID);

				DevChipInstance viewChip = DevChipInstance.LoadFromDescriptionTest(description, chipLibrary).devChip;
				viewChip.SetSimChip(simChipToView);

				controller.CancelEverything();
				chipViewStack.Push(viewChip);
				viewedChip = viewChip;
				UpdateViewedChipsString();
			}
		}

		public void ReturnToPreviousViewedChip()
		{
			if (chipViewStack.Count > 1)
			{
				chipViewStack.Pop();
				viewedChip = chipViewStack.Peek();
				controller.CancelEverything();
				UpdateViewedChipsString();
			}
		}

		public bool AlwaysDrawDevPinNames => AlwaysDrawPinNames(description.Prefs_MainPinNamesDisplayMode);
		public bool AlwaysDrawSubChipPinNames => AlwaysDrawPinNames(description.Prefs_ChipPinNamesDisplayMode);

		bool AlwaysDrawPinNames(int prefIndex) => prefIndex == PreferencesMenu.DisplayMode_Always || (prefIndex == PreferencesMenu.DisplayMode_TabToggle && PinNameDisplayIsTabToggledOn);

		void HandleProjectInput()
		{
			if (!simPaused) lastBreakpointHit = null;

			if (UIDrawer.ActiveMenu is UIDrawer.MenuType.None)
			{
				// Step to next simulation frame when paused
				if (simPaused && KeyboardShortcuts.SimNextStepShortcutTriggered)
				{
					advanceSingleSimStep = true;
				}

				if (InputHelper.IsKeyDownThisFrame(KeyCode.Tab))
				{
					PinNameDisplayIsTabToggledOn = !PinNameDisplayIsTabToggledOn;
				}
			}


			PreferencesMenu.HandleKeyboardShortcuts();
		}

		void UpdateViewedChipsString()
		{
			string[] viewedChipNames = chipViewStack.Select(c => c.ChipName).SkipLast(1).Reverse().ToArray();
			viewedChipsString = "Viewing: " + string.Join(" > ", viewedChipNames);
		}


		public void SaveFromDescription(ChipDescription saveChipDescription, SaveMode saveMode = SaveMode.Normal)
		{
			bool saveGlobally = ViewedChip.LastSavedDescription != null &&
			                    chipLibrary.IsGlobalChip(ViewedChip.LastSavedDescription.Name);
			if (!TrySaveFromDescription(saveChipDescription, saveMode, saveGlobally, out string error))
			{
				Debug.LogWarning("Could not save chip: " + error);
			}
		}

		public bool TrySaveFromDescription(
			ChipDescription saveChipDescription,
			SaveMode saveMode,
			bool saveGlobally,
			out string error)
		{
			if (!GlobalChipManager.ValidateSave(saveChipDescription, this, saveMode, saveGlobally, out error))
			{
				return false;
			}

			ChipDescription previousDescription = ViewedChip.LastSavedDescription;
			bool updatingExisting = previousDescription != null && saveMode != SaveMode.SaveAs;
			bool wasGlobal = updatingExisting && chipLibrary.IsGlobalChip(previousDescription.Name);
			bool scopeChanged = updatingExisting && wasGlobal != saveGlobally;
			bool renaming = updatingExisting &&
			                !string.Equals(previousDescription.Name, saveChipDescription.Name, StringComparison.Ordinal);

			// If this chip hasn't been saved before, it can't have been used anyway so no need to update anything
			// (same thing if saving a new version of it)
			if (updatingExisting)
			{
				UpdateAndSaveAffectedChips(previousDescription, saveChipDescription, false);
			}

			if (saveMode is SaveMode.Rename || scopeChanged)
			{
				string nameOld = previousDescription.Name;
				Saver.RenameChip(nameOld, saveChipDescription, description.ProjectName, wasGlobal, saveGlobally);
				CombinationalChipCacheManager.DeletePersistentCache(nameOld, description.ProjectName);
				if (renaming) TryUpdateChipTests(() => Saver.RenameChipTests(nameOld, saveChipDescription.Name, description.ProjectName));
				chipLibrary.NotifyChipRenamed(saveChipDescription, nameOld, saveGlobally);
				if (renaming)
				{
					RenameStarred(saveChipDescription.Name, nameOld, false, false);
					EnsureChipRenamedInCollections(nameOld, saveChipDescription.Name);
				}
				UpdateAndSaveProjectDescription();

				if (wasGlobal && saveGlobally && renaming)
				{
					GlobalChipManager.PropagateGlobalRename(nameOld, saveChipDescription.Name, description.ProjectName);
				}
				else if (wasGlobal && !saveGlobally)
				{
					GlobalChipManager.RemoveMenuReferencesAfterDemotion(nameOld, description.ProjectName);
				}
			}
			else
			{
				Saver.SaveChip(saveChipDescription, description.ProjectName, saveGlobally);

				chipLibrary.NotifyChipSaved(saveChipDescription, saveGlobally);
				bool isNewChip = !ChipHasBeenSavedBefore || saveMode is SaveMode.SaveAs;

				// New chips are automatically starred
				if (isNewChip)
				{
					SetStarred(saveChipDescription.Name, true, false, false);
					UpdateAndSaveProjectDescription();
				}
			}

			// Keep persistent full-LUT caches in sync with the saved chip and all of its parents.
			// Valid caches are loaded from disk; only missing/outdated caches are rebuilt.
			CombinationalChipCacheManager.RefreshPersistentCachesAfterSave(
				saveChipDescription.Name,
				chipLibrary,
				description.ProjectName);

			// Notify the chip itself that it has been saved
			ViewedChip.NotifySaved(saveChipDescription);
			SearchPopup.AddRecentChip(saveChipDescription.Name);
			CameraController.NotifyChipNameChanged(saveChipDescription.Name);
			Autosave.Clear();
			error = string.Empty;
			return true;
		}

		// Saves the chip being edited under the name it has. Returns false if it has no name yet or
		// cannot be saved as it is; the save menu then says why.
		public bool TrySaveEditedChip()
		{
			while (chipViewStack.Count > 1) ReturnToPreviousViewedChip();
			if (!ChipHasBeenSavedBefore) return false;

			bool saveGlobally = chipLibrary.IsGlobalChip(EditedChip.LastSavedDescription.Name);
			return TrySaveFromDescription(DescriptionCreator.CreateChipDescription(EditedChip), SaveMode.Normal, saveGlobally, out _);
		}

		// Of the chip being edited, also while looking inside one of its parts.
		public bool ActiveChipHasUnsavedChanges() => HasUnsavedChanges(EditedChip, chipLibrary);

		// A cheap hash of everything DescriptionCreator.CreateChipDescription saves from the chip
		// (plus the saved description it is compared with). When it has not changed, the result of
		// the full comparison, which serializes the whole chip, has not changed either.
		public int EditedChipFingerprint()
		{
			DevChipInstance chip = EditedChip;
			HashCode hash = new();
			hash.Add(chip);
			hash.Add(chip.LastSavedDescription);
			hash.Add(chip.Elements.Count);
			hash.Add(chip.Wires.Count);

			foreach (IMoveable element in chip.Elements)
			{
				if (element is DevPinInstance devPin)
				{
					hash.Add(devPin.ID);
					hash.Add(devPin.Position);
					hash.Add(devPin.IsInputPin);
					hash.Add(devPin.Pin.Name);
					hash.Add(devPin.Pin.bitCount);
					hash.Add(devPin.Pin.Colour);
					hash.Add(devPin.pinValueDisplayMode);
				}
				else if (element is SubChipInstance subchip)
				{
					hash.Add(subchip.ID);
					hash.Add(subchip.Position);
					hash.Add(subchip.Description.Name);
					hash.Add(subchip.Label);
					hash.Add(subchip.RomFile);
					hash.Add(subchip.RomFileStart);
					hash.Add(subchip.MirrorX);
					hash.Add(subchip.MirrorY);
					if (subchip.InternalData != null)
					{
						foreach (uint word in subchip.InternalData) hash.Add(word);
					}

					if (!subchip.IsBus)
					{
						foreach (PinInstance pin in subchip.OutputPins) hash.Add(pin.Colour);
					}
				}
			}

			foreach (WireInstance wire in chip.Wires)
			{
				hash.Add(wire.SourcePin?.Address.PinOwnerID);
				hash.Add(wire.SourcePin?.Address.PinID);
				hash.Add(wire.TargetPin?.Address.PinOwnerID);
				hash.Add(wire.TargetPin?.Address.PinID);
				hash.Add(wire.ConnectedWire);
				hash.Add(wire.SourceConnectionInfo.wireConnectionSegmentIndex);
				hash.Add(wire.TargetConnectionInfo.wireConnectionSegmentIndex);
				hash.Add(wire.WirePointCount);
				for (int i = 0; i < wire.WirePointCount; i++) hash.Add(wire.GetWirePoint(i));
			}

			return hash.ToHashCode();
		}

		// Compares a chip with its saved description, as the editor would describe that description:
		// with the editor's pin colours and at least the size its pins and name need.
		public static bool HasUnsavedChanges(DevChipInstance chip, ChipLibrary library)
		{
			// If chip has no last saved description, then has unsaved changes if any elements have been placed inside it
			if (chip.LastSavedDescription == null)
			{
				return chip.Elements.Count > 0;
			}

			ChipDescription saved = DescriptionCreator.WithEditorSize(Saver.WithEditorPinColours(chip.LastSavedDescription, library));
			return Saver.HasUnsavedChanges(saved, DescriptionCreator.CreateChipDescription(chip));
		}

		public void CreateBlankDevChip()
		{
			CameraController.ForgetView(string.Empty); // the last chip without a name may have been anywhere
			controller = new ChipInteractionController(this);
			DevChipInstance devChip = new();
			devChip.SetSimChip(new SimChip());
			SetNewActiveDevChip(devChip);
		}

		public void LoadDevChipOrCreateNewIfDoesntExist(string chipName)
		{
			// Opening a chip of another project brings it (and what it uses) into this one.
			ImportExternalChip(chipName);
			if (chipLibrary.TryGetChipDescription(chipName, out ChipDescription description))
			{
				controller = new ChipInteractionController(this);

				(DevChipInstance devChip, bool anyElementFailedToLoad) = DevChipInstance.LoadFromDescriptionTest(description, chipLibrary);

				// If any element (subchip, wire) failed to load, then save the updated description right away so that we have the correct version
				if (anyElementFailedToLoad)
				{
					ChipDescription descNew = DescriptionCreator.CreateChipDescription(devChip);
					SetNewActiveDevChip(devChip); // needs to be set before saving
					SaveFromDescription(descNew);
				}

				SimChip simChip = SandwiredEngine.BuildChip(devChip.LastSavedDescription, chipLibrary);
				devChip.SetSimChip(simChip);
				SetNewActiveDevChip(devChip);
			}
			else
			{
				CreateBlankDevChip();
			}
		}

		// ---- Changes kept by Autosave ----

		public bool WouldChange(RecoveryFile unsaved) => HasUnsavedChanges(LoadUnsaved(unsaved), chipLibrary);

		// Opens the chip as it was when it was kept: still with unsaved changes.
		public void OpenUnsavedChip(RecoveryFile unsaved)
		{
			DevChipInstance devChip = LoadUnsaved(unsaved);
			devChip.SetSimChip(SandwiredEngine.BuildChip(DescriptionCreator.CreateChipDescription(devChip), chipLibrary));
			controller = new ChipInteractionController(this);
			SetNewActiveDevChip(devChip);
		}

		DevChipInstance LoadUnsaved(RecoveryFile unsaved)
		{
			(DevChipInstance devChip, _) = DevChipInstance.LoadFromDescriptionTest(unsaved.Chip, chipLibrary);
			if (!string.IsNullOrEmpty(unsaved.SavedName) && chipLibrary.TryGetChipDescription(unsaved.SavedName, out ChipDescription saved))
			{
				devChip.NotifySaved(saved);
			}
			else
			{
				devChip.LastSavedDescription = null;
				devChip.AllParentChipNames.Clear();
			}

			return devChip;
		}

		void SetNewActiveDevChip(DevChipInstance devChip)
		{
			ResetReplayStateForChipChange();
			Autosave.Clear();
			editModeChip = devChip;
			chipViewStack.Clear();
			chipViewStack.Push(devChip);
			viewedChip = devChip;
			viewedChipsString = string.Empty;

			if (devChip.LastSavedDescription != null)
			{
				SearchPopup.AddRecentChip(devChip.LastSavedDescription.Name);
			}
		}

		void ResetReplayStateForChipChange()
		{
			SimulationReplayRecorder.Reset();
			lock (replayControlLock)
			{
				pendingReplayCommand = ReplayControlCommand.None;
				latestReplayRecording = null;
				latestReplayResult = default;
				replayStatus = "Idle";
			}
		}

		// Key chip has been bound to a different key, so simulation must be updated
		public void NotifyKeyChipBindingChanged(SubChipInstance keyChip, char newKey)
		{
			SimChip simChip = rootSimChip.GetSubChipFromID(keyChip.ID);
			simChip.InternalState[0] = newKey;
			keyChip.SetKeyChipActivationChar(newKey);
		}

		// Chip's pulse width has been changed, so simulation must be updated
		public void NotifyPulseWidthChanged(SubChipInstance chip, uint widthNew)
		{
			SimChip simChip = rootSimChip.GetSubChipFromID(chip.ID);
			simChip.InternalState[0] = widthNew;
			chip.InternalData[0] = widthNew;
		}

		// Builds the simulation again from the chips as they are now, and starts it from power-on.
		public void RestartSimulation()
		{
			CombinationalChipCacheManager.NotifyProjectDescriptionsChanged();
			editModeChip.RebuildSimulation();

			// The chips being looked inside show the state of the new simulation.
			DevChipInstance[] views = chipViewStack.Reverse().ToArray();
			for (int i = 1; i < views.Length; i++)
			{
				views[i].SetSimChip(views[i - 1].SimChip.GetSubChipFromID(views[i].SimChip.ID));
			}
		}

		public void NotifyPortNumberChanged(SubChipInstance chip, uint number)
		{
			SimChip simChip = rootSimChip.GetSubChipFromID(chip.ID);
			simChip.InternalState[PortChip.PortIndex] = number;
			chip.InternalData[0] = number;
			SandwiredEngine.NotifyPortNumbersChanged();
		}

		// Rom has been edited, so simulation must be updated
		public void NotifyRomContentsEdited(SubChipInstance romChip)
		{
			SimChip simChip = rootSimChip.GetSubChipFromID(romChip.ID);
			simChip.UpdateInternalState(romChip.InternalData);
		}

		public void NotifyLEDColourChanged(SubChipInstance ledChip, uint colIndex)
		{
			SimChip simChip = rootSimChip.GetSubChipFromID(ledChip.ID);
			simChip.InternalState[0] = colIndex;
			ledChip.InternalData[0] = colIndex;
		}

		public void DeleteChip(string chipToDeleteName)
		{
			// A chip of another project is not in this project; delete it in its own project.
			if (chipLibrary.IsExternalChip(chipToDeleteName)) return;

			bool deletingGlobalChip = chipLibrary.IsGlobalChip(chipToDeleteName);
			// If the current chip only contains the deleted chip directly as a subchip, it will be removed from the sim and everything is fine.
			// However, if it is contained indirectly somewhere within one of the chip's subchips (or their subchips, etc), then it's a bit tricky (and
			// potentially expensive for large chips) to hunt down all references within the simulation and remove them. So, for now at least, simply
			// restart the simulation in this case (this is not ideal though, since state of latches etc will be lost)
			bool simReloadRequired = ChipContainsSubchipIndirectly(ViewedChip, chipToDeleteName);

			if (ChipContainsSubChipDirectly(ViewedChip, chipToDeleteName) || ViewedChip.UndoController.Mentions(chipToDeleteName))
			{
				// if deleted chip is (or was) a subchip of the current chip, clear undo history as it may now be invalid
				// (Todo: maybe handle more gracefully...)
				ViewedChip.UndoController.Clear();
			}


			UpdateAndSaveAffectedChips(chipLibrary.GetChipDescription(chipToDeleteName), null, true);

			// Delete chip save file, remove from library, and update project description
			if (deletingGlobalChip) Saver.DeleteGlobalChip(chipToDeleteName);
			else Saver.DeleteChip(chipToDeleteName, description.ProjectName);
			CombinationalChipCacheManager.DeletePersistentCache(chipToDeleteName, description.ProjectName);
			TryUpdateChipTests(() => Saver.DeleteChipTests(chipToDeleteName, description.ProjectName));
			chipLibrary.RemoveChip(chipToDeleteName);
			CombinationalChipCacheManager.NotifyProjectDescriptionsChanged();
			SetStarred(chipToDeleteName, false, false, false); // ensure removed from starred list
			EnsureChipRemovedFromCollections(chipToDeleteName);
			UpdateAndSaveProjectDescription();
			if (deletingGlobalChip)
			{
				GlobalChipManager.RemoveMenuReferencesAfterDemotion(chipToDeleteName, description.ProjectName);
			}


			// If has deleted the chip that's currently being edited, then open a blank chip
			if (ChipDescription.NameMatch(ViewedChip.ChipName, chipToDeleteName))
			{
				CreateBlankDevChip();
			}
			else
			{
				// Remove any instances of the deleted chip from the active chip
				ViewedChip.DeleteSubchipsByName(chipToDeleteName);
				if (simReloadRequired)
				{
					ViewedChip.RebuildSimulation();
				}
			}
		}

		// Test if chip's subchips (or any of their subchips, etc...) contain the target subchip
		bool ChipContainsSubchipIndirectly(DevChipInstance devChip, string targetSubchip)
		{
			HashSet<string> visited = new(ChipDescription.NameComparer);

			foreach (IMoveable element in devChip.Elements)
			{
				if (element is SubChipInstance subchip && visited.Add(subchip.Description.Name))
				{
					if (ChipContainsSubchipDirectlyOrIndirectly(chipLibrary.GetChipDescription(subchip.Description.Name), targetSubchip))
					{
						return true;
					}
				}
			}

			return false;
		}

		// Test if chip (or any of its subchips, or the subchips' subchips, etc...) contain the target subchip
		bool ChipContainsSubchipDirectlyOrIndirectly(ChipDescription descRoot, string targetSubchip)
		{
			HashSet<string> visited = new(ChipDescription.NameComparer);
			bool found = false;
			SearchRecursive(descRoot);
			return found;

			void SearchRecursive(ChipDescription desc)
			{
				foreach (SubChipDescription sub in desc.SubChips)
				{
					if (found || ChipDescription.NameMatch(sub.Name, targetSubchip))
					{
						found = true;
						return;
					}

					ChipDescription subDescFull = chipLibrary.GetChipDescription(sub.Name);
					if (visited.Add(subDescFull.Name)) // Hasn't visited before
					{
						SearchRecursive(subDescFull);
					}
				}
			}
		}

		bool ChipContainsSubChipDirectly(DevChipInstance chip, string targetName)
		{
			foreach (IMoveable element in chip.Elements)
			{
				if (element is SubChipInstance s && ChipDescription.NameMatch(s.Description.Name, targetName))
				{
					return true;
				}
			}

			return false;
		}

		// Must be called prior to library being updated with the change
		// If deleting, new description can be left null
		void UpdateAndSaveAffectedChips(ChipDescription root_desc, ChipDescription root_descNew, bool willDelete)
		{
			// There a few ways in which chips other than the one currently being edited can be affected, and require resaving:
			// -- A chip is deleted from the library -> all chips that contain the deleted chip must be resaved with that chip and its connections removed
			// -- A chip is renamed -> all chips containing the renamed chip must be resaved with the new name applied
			// -- A chip is saved after removing an input/output pin -> all chips contained the edited chip must be resaved with affected connections removed


			ChipDescription[] affectedChips = chipLibrary.GetDirectParentChips(root_desc.Name);
			bool willRename = !willDelete && !ChipDescription.NameMatch(root_desc.Name, root_descNew.Name);

			HashSet<int> newDesc_AllDevPinIDs = new();
			if (!willDelete)
			{
				foreach (PinDescription p in root_descNew.InputPins) newDesc_AllDevPinIDs.Add(p.ID);
				foreach (PinDescription p in root_descNew.OutputPins) newDesc_AllDevPinIDs.Add(p.ID);
			}

			foreach (ChipDescription desc in affectedChips)
			{
				bool anyChanges = willDelete | willRename;


				(DevChipInstance devChip, bool anyElementFailedToLoad) = DevChipInstance.LoadFromDescriptionTest(desc, chipLibrary);

				anyChanges |= anyElementFailedToLoad;

				if (willDelete)
				{
					devChip.DeleteSubchipsByName(root_desc.Name);
				}
				else
				{
					// Detect deleted dev pins, and remove any connections to the corresponding subchip pins in the affected chip
					foreach (PinDescription p in root_desc.InputPins)
					{
						if (!newDesc_AllDevPinIDs.Contains(p.ID)) anyChanges |= devChip.DeleteWiresAttachedToPinOfSubChip(root_desc.Name, p.ID);
					}

					foreach (PinDescription p in root_desc.OutputPins)
					{
						if (!newDesc_AllDevPinIDs.Contains(p.ID)) anyChanges |= devChip.DeleteWiresAttachedToPinOfSubChip(root_desc.Name, p.ID);
					}
				}

				if (anyChanges)
				{
					ChipDescription updatedDesc = DescriptionCreator.CreateChipDescription(devChip);

					if (willRename)
					{
						for (int i = 0; i < updatedDesc.SubChips.Length; i++)
						{
							if (ChipDescription.NameMatch(updatedDesc.SubChips[i].Name, root_desc.Name))
							{
								updatedDesc.SubChips[i].Name = root_descNew.Name;
							}
						}
					}

					Saver.SaveChip(updatedDesc, this.description.ProjectName, chipLibrary.IsGlobalChip(desc.Name));
					chipLibrary.NotifyChipSaved(updatedDesc);
				}
			}
		}


		public void ToggleGridDisplay()
		{
			description.Prefs_GridDisplayMode = 1 - description.Prefs_GridDisplayMode;
		}

		public bool ShouldSnapToGrid => KeyboardShortcuts.SnapModeHeld || (description.Prefs_Snapping == 1 && ShowGrid) || description.Prefs_Snapping == 2;
		public bool ForceStraightWires => KeyboardShortcuts.StraightLineModeHeld || (description.Prefs_StraightWires == 1 && ShowGrid) || description.Prefs_StraightWires == 2;

		public bool RequestStartReplayRecording(int frameLimit = 5000)
		{
			lock (replayControlLock)
			{
				if (pendingReplayCommand != ReplayControlCommand.None || SimulationReplayRecorder.Enabled) return false;
				pendingReplayFrameLimit = Math.Max(1, frameLimit);
				pendingReplayCommand = ReplayControlCommand.StartRecording;
				replayStatus = "Starting recording...";
				return true;
			}
		}

		public bool RequestStopReplayRecording()
		{
			lock (replayControlLock)
			{
				if (pendingReplayCommand != ReplayControlCommand.None || !SimulationReplayRecorder.Enabled) return false;
				pendingReplayCommand = ReplayControlCommand.StopRecording;
				replayStatus = "Stopping recording...";
				return true;
			}
		}

		public bool RequestReplayLatest()
		{
			lock (replayControlLock)
			{
				if (pendingReplayCommand != ReplayControlCommand.None ||
				    latestReplayRecording == null ||
				    latestReplayRecording.FrameCount == 0)
				{
					return false;
				}

				pendingReplayCommand = ReplayControlCommand.ReplayLatest;
				replayStatus = simPaused ? "Replay queued..." : "Replay requires paused simulation";
				return true;
			}
		}

		void ProcessReplayControlCommand(SimChip simChip)
		{
			ReplayControlCommand command;
			int frameLimit;
			SimulationReplayRecording recording;

			lock (replayControlLock)
			{
				command = pendingReplayCommand;
				if (command == ReplayControlCommand.None) return;

				pendingReplayCommand = ReplayControlCommand.None;
				frameLimit = pendingReplayFrameLimit;
				recording = latestReplayRecording;
			}

			switch (command)
			{
				case ReplayControlCommand.StartRecording:
					SimulationReplayRecorder.StartRecording(frameLimit);
					lock (replayControlLock)
					{
						latestReplayResult = default;
						replayStatus = $"Recording (limit {frameLimit:N0} frames)...";
					}
					break;

				case ReplayControlCommand.StopRecording:
					{
						SimulationReplayRecording stopped = SimulationReplayRecorder.StopRecording();
						lock (replayControlLock)
						{
							latestReplayRecording = stopped;
							string suffix = stopped.Truncated ? " (truncated)" : string.Empty;
							replayStatus = $"Recorded {stopped.FrameCount:N0} frames{suffix}";
						}
						break;
					}

				case ReplayControlCommand.ReplayLatest:
					{
						if (!simPaused)
						{
							lock (replayControlLock) replayStatus = "Pause simulation before replay";
							break;
						}

						if (recording == null || recording.FrameCount == 0 || simChip == null)
						{
							lock (replayControlLock) replayStatus = "No replay recording available";
							break;
						}

						SimulationReplayResult result = SimulationReplayRecorder.Replay(
							recording,
							simChip,
							inputPins,
							audioState.simAudio);

						lock (replayControlLock)
						{
							latestReplayResult = result;
							replayStatus = result.Success
								? $"Replay OK: {result.FramesReplayed:N0} frames matched"
								: $"Replay FAILED: {result.Message}";
						}
						break;
					}
			}
		}

		public void NotifyExit()
		{
			Autosave.OnProjectClosed();
			StopRunning();
		}

		// Also when the game ends without the player closing the project.
		public void StopRunning()
		{
			simThreadActive = false;
			PortHub.CloseAll();
		}

		// Keeps the simulation going until the project closes. Without this an exception, e.g. from an
		// edit that arrives at a bad moment, would end the thread and freeze the circuit for good.
		void SimThread()
		{
			const int healthyRunMs = 2000;
			const int failuresBeforeRebuild = 3;
			int failures = 0;
			string lastFailure = null;

			while (simThreadActive)
			{
				Stopwatch run = Stopwatch.StartNew();
				try
				{
					RunSimulationLoop();
				}
				catch (Exception e) when (e is not ThreadAbortException)
				{
					if (run.ElapsedMilliseconds > healthyRunMs) failures = 0;
					failures++;

					string failure = e.ToString();
					if (failure != lastFailure) Debug.LogWarning("The simulation stopped and is started again: " + failure);
					lastFailure = failure;

					if (failures == failuresBeforeRebuild) simulationRebuildNeeded = true;
					Thread.Sleep(failures < failuresBeforeRebuild ? 20 : 250);
				}
			}
		}

		// The circuit in the simulation no longer works: builds it again from the chip on the board.
		void RebuildFailedSimulation()
		{
			simulationRebuildNeeded = false;
			try
			{
				RestartSimulation();
			}
			catch (Exception e)
			{
				Debug.LogWarning("Could not build the simulation again: " + e.Message);
			}
		}

		void RunSimulationLoop()
		{
			const int performanceTimeWindowMs = (int)(SimulationPerformanceTimeWindowSec * 1000);
			Queue<long> tickCounterOverTimeWindow = new();
			int simLastMainThreadSyncFrame = -1;
			int stepsTogether = 1;

			Stopwatch stopwatch = new();
			Stopwatch stopwatchTotal = Stopwatch.StartNew();
			StepPacer pacer = new();
			Stopwatch paceStopwatch = Stopwatch.StartNew();

			while (simThreadActive)
			{
				SandwiredEngine.ApplyPendingModifications();

				// Power-on/topology settling is not a simulation tick and must also run
				// while the user has the simulator paused. No clock edge or sequential
				// component is advanced by EnsureInitialized().
				SandwiredEngine.StepsPerClockTransition = stepsPerClockTransition;
				SimChip initChip = rootSimChip;
				if (initChip != null)
				{
					SandwiredEngine.EnsureInitialized(initChip, inputPins, audioState.simAudio);
				}

				ProcessReplayControlCommand(initChip);

				// ---- A new frame has been reached on main thread  ----
				if (mainThreadFrameCount > simLastMainThreadSyncFrame)
				{
					simLastMainThreadSyncFrame = mainThreadFrameCount;
					// Update graphical state from sim
					// Note: update graphical state even when paused so that subchips are automatically if viewed
					SandwiredEngine.SynchronizePins();
					DevChipInstance viewed = ViewedChip;
					viewed.UpdateStateFromSim(viewed.SimChip, !CanEditViewedChip);

					// Log sim time
					if (debug_logSimTime)
					{
						double elapsedMs = stopwatchTotal.ElapsedTicks * (1000.0 / Stopwatch.Frequency);
						int frame = SandwiredEngine.SimulationFrame;
						if (frame > 0) UnityEngine.Debug.Log($"Avg sim step time: {elapsedMs / frame} ms NumSteps: {frame} secs: {elapsedMs / 1000.0:0.00}");
					}
				}

				// If sim is paused, sleep a bit and then check again
				// Also handle advancing a single step
				if (simPaused && !advanceSingleSimStep)
				{
					SandwiredEngine.UpdatePaused();
					stopwatchTotal.Stop();
					Thread.Sleep(10);
					pacer.Reset();
					paceStopwatch.Restart();
					continue;
				}

				bool singleStep = advanceSingleSimStep;
				if (advanceSingleSimStep)
				{
					simPausedSingleStepCounter++;
					advanceSingleSimStep = false;
				}
				else simPausedSingleStepCounter = 0;

				double targetTickDurationMs = 1000.0 / targetTicksPerSecond;
				stopwatch.Restart();
				if (!stopwatchTotal.IsRunning) stopwatchTotal.Start();

				// ---- Run sim ----
				SandwiredEngine.StepsPerClockTransition = stepsPerClockTransition;
				SimChip simChip = rootSimChip;
				if (simChip == null) continue; // Could potentially be null for a frame when switching between chips
				SandwiredEngine.SetInspectionChip(ViewedSimChip);

				// On the GPU several steps run in one go: as many as take a few milliseconds.
				const double togetherMs = 4;
				double stepsDue = Math.Max(1, togetherMs / targetTickDurationMs);
				int steps = SandwiredEngine.RunSteps(simChip, inputPins, audioState.simAudio, singleStep ? 1 : (int)Math.Min(stepsDue, stepsTogether));
				double runMs = stopwatch.Elapsed.TotalMilliseconds;
				if (runMs > togetherMs) stepsTogether = Math.Max(1, stepsTogether / 2);
				else if (runMs < togetherMs / 2 && steps == stepsTogether && stepsTogether < 1024) stepsTogether *= 2;
				targetTickDurationMs *= steps;

				Breakpoint breakpointHit = SimulationBreakpoints.Check(simChip);
				if (breakpointHit != null)
				{
					lastBreakpointHit = breakpointHit.Describe();
					description.Prefs_SimPaused = true;
				}

				// ---- Wait some amount of time (if needed) to try to hit the target ticks per second ----
				double sinceLastPaceMs = paceStopwatch.Elapsed.TotalMilliseconds;
				paceStopwatch.Restart();
				int sleepMs = pacer.Next(targetTickDurationMs, sinceLastPaceMs);
				if (sleepMs > 0) Thread.Sleep(sleepMs);

				// ---- Update perf counter (measures average num ticks over last n seconds) ----
				long elapsedMsTotal = stopwatchTotal.ElapsedMilliseconds;
				for (int i = 0; i < steps; i++) tickCounterOverTimeWindow.Enqueue(elapsedMsTotal);
				while (tickCounterOverTimeWindow.Count > 0)
				{
					if (elapsedMsTotal - tickCounterOverTimeWindow.Peek() > performanceTimeWindowMs)
					{
						tickCounterOverTimeWindow.Dequeue();
					}
					else break;
				}

				if (tickCounterOverTimeWindow.Count > 0)
				{
					double activeWindowMs = elapsedMsTotal - tickCounterOverTimeWindow.Peek();
					if (activeWindowMs > 0)
					{
						simAvgTicksPerSec = tickCounterOverTimeWindow.Count / activeWindowMs * 1000;
					}
				}
			}
		}

		// The simulation thread's loop, run inside one frame: honours pause, single steps and
		// breakpoints, and runs as many steps as the target rate asks for within a time budget.
		void RunMainThreadSimulationFrame()
		{
			SandwiredEngine.ApplyPendingModifications();
			SandwiredEngine.StepsPerClockTransition = stepsPerClockTransition;
			SimChip root = rootSimChip;
			if (root == null) return;

			SandwiredEngine.EnsureInitialized(root, inputPins, audioState.simAudio);
			ProcessReplayControlCommand(root);

			int steps;
			if (simPaused)
			{
				mainThreadTickDebt = 0;
				steps = advanceSingleSimStep ? 1 : 0;
				if (advanceSingleSimStep) simPausedSingleStepCounter++;
				advanceSingleSimStep = false;
			}
			else
			{
				simPausedSingleStepCounter = 0;
				mainThreadTickDebt = Math.Min(mainThreadTickDebt + targetTicksPerSecond * Time.unscaledDeltaTime, targetTicksPerSecond);
				steps = (int)mainThreadTickDebt;
				mainThreadTickDebt -= steps;
			}

			if (steps == 0) SandwiredEngine.UpdatePaused();

			Stopwatch budget = Stopwatch.StartNew();
			int ran = 0;
			while (ran < steps)
			{
				SandwiredEngine.SetInspectionChip(ViewedSimChip);
				SandwiredEngine.RunStep(root, inputPins, audioState.simAudio);
				ran++;

				Breakpoint hit = SimulationBreakpoints.Check(root);
				if (hit != null)
				{
					lastBreakpointHit = hit.Describe();
					description.Prefs_SimPaused = true;
					break;
				}

				// Drop the backlog rather than letting a slow circuit freeze the page.
				if (budget.Elapsed.TotalMilliseconds > MainThreadSimBudgetMs)
				{
					mainThreadTickDebt = 0;
					break;
				}
			}

			if (!simPaused && Time.unscaledDeltaTime > 0) simAvgTicksPerSec = ran / Time.unscaledDeltaTime;
			ViewedChip.UpdateStateFromSim(ViewedSimChip, !CanEditViewedChip);
		}

		// Recorded chip tests are a convenience; failing to move or delete them must never
		// break a rename or delete of the chip itself.
		static void TryUpdateChipTests(Action update)
		{
			try
			{
				update();
			}
			catch (Exception e)
			{
				Debug.LogWarning("Could not update recorded chip tests: " + e.Message);
			}
		}

		public void UpdateAndSaveProjectDescription()
		{
			ProjectDescription newDesc = description;
			newDesc.AllCustomChipNames = chipLibrary.GetAllCustomChipNames();
			UpdateAndSaveProjectDescription(newDesc);
		}

		public void UpdateAndSaveProjectDescription(ProjectDescription editedProjectDesc)
		{
			description = editedProjectDesc;
			SaveCurrentProjectDescription();
		}

		// Copies a chip of another project (and everything it uses) into this project, so it
		// can be placed and edited here. Built-in and shared chips are left untouched. Called
		// when the player uses a chip that only exists in another project.
		public void ImportExternalChip(string chipName)
		{
			if (ExternalChipImporter.Import(chipLibrary, chipName, chip => Saver.SaveChip(chip, description.ProjectName)))
			{
				UpdateAndSaveProjectDescription();
			}
		}

		public void SaveCurrentProjectDescription()
		{
			Saver.SaveProjectDescription(description);
		}

		public void RenameCollection(int collectionIndex, string nameNew, bool autoSave = true)
		{
			ChipCollection collection = description.ChipCollections[collectionIndex];
			RenameStarred(nameNew, collection.Name, true, false);
			collection.Name = nameNew;
			collection.UpdateDisplayStrings();

			if (autoSave) SaveCurrentProjectDescription();
		}

		// Rename starred chip/collection (if is starred)
		public void RenameStarred(string nameNew, string nameOld, bool isCollection, bool autoSave = true)
		{
			List<StarredItem> starred = description.StarredList;
			bool modified = false;
			for (int i = 0; i < starred.Count; i++)
			{
				if (starred[i].IsCollection == isCollection && ChipDescription.NameMatch(starred[i].Name, nameOld))
				{
					starred[i] = new StarredItem(nameNew, isCollection);
					modified = true;
					break;
				}
			}

			if (autoSave && modified) SaveCurrentProjectDescription();
		}

		public void SetStarred(string chipName, bool star, bool isCollection, bool autoSave = true)
		{
			List<StarredItem> starred = description.StarredList;
			bool alreadyStarred = false;
			bool modified = false;

			for (int i = 0; i < starred.Count; i++)
			{
				if (starred[i].IsCollection == isCollection && ChipDescription.NameMatch(chipName, starred[i].Name))
				{
					if (!star)
					{
						modified = true;
						starred.RemoveAt(i);
					}

					alreadyStarred = true;
					break;
				}
			}

			if (star && !alreadyStarred)
			{
				modified = true;
				starred.Add(new StarredItem(chipName, isCollection));
			}

			if (autoSave && modified) SaveCurrentProjectDescription();
		}

		void EnsureChipRenamedInCollections(string chipNameOld, string chipNameNew)
		{
			foreach (ChipCollection collection in description.ChipCollections)
			{
				for (int i = 0; i < collection.Chips.Count; i++)
				{
					if (ChipDescription.NameMatch(collection.Chips[i], chipNameOld))
					{
						collection.Chips[i] = chipNameNew;
						return;
					}
				}
			}
		}

		void EnsureChipRemovedFromCollections(string chipNameToRemove)
		{
			foreach (ChipCollection collection in description.ChipCollections)
			{
				for (int i = 0; i < collection.Chips.Count; i++)
				{
					if (ChipDescription.NameMatch(collection.Chips[i], chipNameToRemove))
					{
						collection.Chips.RemoveAt(i);
						return;
					}
				}
			}
		}
	}
}
