using System;
using System.Collections.Generic;
using DLS.Graphics;
using Seb.Helpers;
using Seb.Types;
using Seb.Vis.UI;
using UnityEngine;
using ContextMenu = DLS.Graphics.ContextMenu;
using Object = UnityEngine.Object;

namespace DLS.Game
{
	public static class CameraController
	{
		public const float StartupOrthoSize = 5;
		// Closer on a phone so chips and pins are big enough to hit with a finger.
		public const float MobileStartupOrthoSize = 3;

		static readonly float zoomSpeed = 1f;
		static readonly bool zoomToMouse = true;
		public static readonly Vector2 zoomRange = new(0.2f, 64);
		static Camera camera;
		static Transform camT;
		static bool isMovingCamera;
		static bool isDragZoomingCamera;
		static Vector2 dragZoomMousePrev;

		static Vector2 mouseDragScreenPosOld;

		static ViewState customizeView = new();
		static ViewState mainMenuView = new();
		public static ViewState activeView;
		static Dictionary<string, ViewState> chipViewStateLookup = new();

		static bool CanMove => UIDrawer.ActiveMenu is UIDrawer.MenuType.None or UIDrawer.MenuType.BottomBarMenuPopup or UIDrawer.MenuType.ChipCustomization;
		static bool CanZoom => UIDrawer.ActiveMenu is UIDrawer.MenuType.None or UIDrawer.MenuType.BottomBarMenuPopup or UIDrawer.MenuType.ChipCustomization;
		static bool CanStartNewInput => !InteractionState.MouseIsOverUI;

		static bool InChipView => UIDrawer.ActiveMenu != UIDrawer.MenuType.ChipCustomization;

		public static void Reset()
		{
			chipViewStateLookup = new Dictionary<string, ViewState>();
			customizeView = new ViewState();
			mainMenuView = new ViewState();
			activeView = new ViewState();

			camera = Object.FindAnyObjectByType<Camera>();
			camT = camera.transform;

			UpdateCameraState();
			camera.backgroundColor = DrawSettings.ActiveTheme.BackgroundCol;
		}

		public static void Update()
		{
			ViewState newActiveViewState = GetActiveViewState();
			if (activeView != newActiveViewState)
			{
				activeView = newActiveViewState;
			}
			else
			{
				if (KeyboardShortcuts.ResetCameraShortcutTriggered)
				{
					chipViewStateLookup.Remove(Project.ActiveProject.ViewedChip.ChipName);
				}

				Vector2 mouseScreenPos = InputHelper.MousePos;
				Vector2 mouseWorldPos = camera.ScreenToWorldPoint(mouseScreenPos);

				HandlePanInput(mouseScreenPos, mouseWorldPos);
				HandleZoomInput(mouseScreenPos);
			}

			UpdateCameraState();
		}

		// Pan with middle-mouse drag or alt+left-mouse drag
		static void HandlePanInput(Vector2 mouseScreenPos, Vector2 mouseWorldPos)
		{
			if (CanMove)
			{
				bool altLeftMouseDown = KeyboardShortcuts.CameraActionKeyHeld && InputHelper.IsMouseDownThisFrame(MouseButton.Left);
				bool middleMouseDown = InputHelper.IsMouseDownThisFrame(MouseButton.Middle);

				if ((altLeftMouseDown || middleMouseDown) && !isDragZoomingCamera)
				{
					mouseDragScreenPosOld = mouseScreenPos;
					isMovingCamera = CanStartNewInput;
					ContextMenu.CloseContextMenu();
				}

				if ((InputHelper.IsMouseHeld(MouseButton.Middle) || InputHelper.IsMouseHeld(MouseButton.Left)) && isMovingCamera)
				{
					Vector2 mouseWorldPosOld = camera.ScreenToWorldPoint(mouseDragScreenPosOld);
					MovePosition(mouseWorldPosOld - mouseWorldPos);
					mouseDragScreenPosOld = mouseScreenPos;
				}
			}

			// Release
			if (InputHelper.IsMouseUpThisFrame(MouseButton.Middle) || InputHelper.IsMouseUpThisFrame(MouseButton.Left))
			{
				isMovingCamera = false;
			}
		}

		// Zoom with middle mouse scroll, or alt+right-mouse drag
		static void HandleZoomInput(Vector2 mouseScreenPos)
		{
			if (CanStartNewInput && CanZoom)
			{
				Vector2 mouseWorldPosAfterPanning = camera.ScreenToWorldPoint(mouseScreenPos);
				float zoomPrev = activeView.OrthoSize;
				float targetZoom = zoomPrev;

				if (isDragZoomingCamera)
				{
					Vector2 delta = mouseScreenPos - dragZoomMousePrev;
					dragZoomMousePrev = mouseScreenPos;
					float zoomDeltaRaw = -delta.magnitude * Mathf.Sign(Mathf.Abs(delta.x) > Mathf.Abs(delta.y) ? delta.x : -delta.y);
					float zoomDelta = zoomDeltaRaw / Screen.width * zoomSpeed * 5 * zoomPrev;
					targetZoom = zoomPrev + zoomDelta;
				}
				// Middle-mouse scroll zoom
				else if (CanMiddleMouseZoom())
				{
					float deltaZoom = -InputHelper.MouseScrollDelta.y * zoomPrev * zoomSpeed * 0.1f;
					targetZoom = zoomPrev + deltaZoom;
				}

				SetZoom(targetZoom);

				if (zoomPrev != activeView.OrthoSize)
				{
					ContextMenu.CloseContextMenu();

					// Adjust cam pos to centre zoom on mouse
					if (zoomToMouse && CanMove && !isDragZoomingCamera)
					{
						Vector2 mouseWorldPosAfterZoom = camera.ScreenToWorldPoint(mouseScreenPos);
						MovePosition(mouseWorldPosAfterPanning - mouseWorldPosAfterZoom);
					}
				}


				// Alt-left mouse drag zoom
				if (InputHelper.IsMouseDownThisFrame(MouseButton.Right) && KeyboardShortcuts.CameraActionKeyHeld && !isMovingCamera)
				{
					isDragZoomingCamera = true;
					dragZoomMousePrev = mouseScreenPos;
				}
			}

			if (InputHelper.IsMouseUpThisFrame(MouseButton.Right))
			{
				isDragZoomingCamera = false;
			}
		}

		// shift scroll reserved for adjusting spacing when placing multiple elements
		static bool CanMiddleMouseZoom() =>
			!BottomBarUI.MouseIsOverBar() &&
			!(InputHelper.ShiftIsHeld && Project.ActiveProject.controller.IsPlacingElements) &&
			InputHelper.IsMouseInGameWindow();

		static void MovePosition(Vector2 delta)
		{
			activeView.Pos += delta;

			UpdateCameraState();
		}

		static void SetZoom(float zoom)
		{
			activeView.OrthoSize = Math.Clamp(zoom, zoomRange.x, zoomRange.y);

			UpdateCameraState();
		}

		// Touch interface: one finger dragged on empty space moves the view. Started by the
		// interaction controller when a press lands on nothing; ends when the finger lifts.
		public static void StartDragPan()
		{
			if (!CanMove || isDragZoomingCamera) return;
			mouseDragScreenPosOld = InputHelper.MousePos;
			isMovingCamera = true;
			ContextMenu.CloseContextMenu();
		}

		// Forgets the stored view of the chip being edited, so it is fitted to the screen again.
		public static void FitViewToChip()
		{
			Project project = Project.ActiveProject;
			if (project == null) return;
			chipViewStateLookup.Remove(project.ViewedChip.ChipName);
		}

		public static void ForgetView(string chipName) => chipViewStateLookup.Remove(chipName);

		// Views are kept by chip name, and another project can have chips of the same names.
		public static void ForgetAllViews() => chipViewStateLookup.Clear();

		// Zooms by a factor (below 1 zooms in) around a point given in screen pixels.
		public static void ZoomAround(Vector2 screenPos, float factor)
		{
			if (camera == null || activeView == null || !CanZoom) return;
			Vector2 worldBefore = camera.ScreenToWorldPoint(screenPos);
			SetZoom(activeView.OrthoSize * factor);
			Vector2 worldAfter = camera.ScreenToWorldPoint(screenPos);
			MovePosition(worldBefore - worldAfter);
		}

		// The zoom shown in the desktop top bar: 100% is the zoom a new chip opens at.
		public static float ZoomPercent => activeView == null ? 100 : StartupOrthoSize / activeView.OrthoSize * 100;

		// Zooms around the middle of the part of the screen the board takes up.
		public static void ZoomAroundBoardCentre(float factor) => ZoomAround(DesktopLayout.BoardRectPixels.center, factor);

		/// <summary>
		/// Native touch navigation for mobile builds. The previous/current centres are
		/// screen-space pinch centres; distance ratio controls zoom. Keeping the old
		/// centre's world position under the new centre makes pan + pinch feel like one gesture.
		/// </summary>
		public static void ApplyMobilePanZoom(Vector2 previousCentre, Vector2 currentCentre, float previousDistance, float currentDistance)
		{
			if (camera == null || activeView == null || (!CanMove && !CanZoom)) return;
			if (previousDistance <= 0.001f || currentDistance <= 0.001f) return;

			Vector2 worldAnchorBefore = camera.ScreenToWorldPoint(previousCentre);

			if (CanZoom)
			{
				float targetZoom = activeView.OrthoSize * (previousDistance / currentDistance);
				SetZoom(targetZoom);
			}

			if (CanMove)
			{
				Vector2 worldAnchorAfter = camera.ScreenToWorldPoint(currentCentre);
				MovePosition(worldAnchorBefore - worldAnchorAfter);
			}

			ContextMenu.CloseContextMenu();
		}

		static void UpdateCameraState()
		{
			Vector2 pos2D = activeView.Pos;
			camT.position = new Vector3(pos2D.x, pos2D.y, -10);
			camera.orthographicSize = activeView.OrthoSize;
		}

		static ViewState GetActiveViewState()
		{
			ViewState activeOld = activeView;
			ViewState activeViewNew;

			if (UIDrawer.ActiveMenu == UIDrawer.MenuType.ChipCustomization)
			{
				if (activeOld != customizeView)
				{
					customizeView = new ViewState();
				}

				activeViewNew = customizeView;
			}
			else if (UIDrawer.ActiveMenu == UIDrawer.MenuType.MainMenu)
			{
				activeViewNew = mainMenuView;
			}
			else
			{
				DevChipInstance viewedChip = Project.ActiveProject.ViewedChip;
				string viewedChipKey = viewedChip.ChipName;

				if (!chipViewStateLookup.TryGetValue(viewedChipKey, out activeViewNew))
				{
					activeViewNew = GetViewForChip(viewedChip);
					chipViewStateLookup.Add(viewedChipKey, activeViewNew);
				}
			}

			return activeViewNew;
		}

		// Calculate view params to fit given chip into screen (or as much as possible within max zoom setting)
		public static ViewState GetViewForChip(DevChipInstance viewedChip)
		{
			Bounds2D bounds = Bounds2D.CreateEmpty();
			foreach (IMoveable element in viewedChip.Elements)
			{
				bounds = Bounds2D.Grow(bounds, element.SelectionBoundingBox);
			}

			foreach (WireInstance wire in viewedChip.Wires)
			{
				float wireWidth = (int)wire.bitCount * DrawSettings.WireThickness;
				for (int i = 1; i < wire.WirePointCount - 1; i++)
				{
					Vector2 a = wire.GetWirePoint(i);
					Vector2 b = wire.GetWirePoint(i + 1);
					Vector2 dir = (b - a).normalized;
					Vector2 perp = new(-dir.y, dir.x);
					bounds = Bounds2D.Grow(bounds, a + perp * wireWidth / 2);
					bounds = Bounds2D.Grow(bounds, a - perp * wireWidth / 2);
				}
			}

			ViewState view = new();
			if (Mathf.Max(bounds.Size.x, bounds.Size.y) < DrawSettings.GridSize) return view;

			// Set cam orthoSize to fit contents of chip on screen
			view.OrthoSize = Mathf.Max(bounds.Height, bounds.Width * 9 / 16f) * 0.5f;
			view.OrthoSize += view.OrthoSize * 0.1f; // Padding

			if (MobileUI.IsActive)
			{
				// Fit the chip into the part of the screen the top bar, the parts panel and the
				// board's own buttons leave free, and centre it there.
				float uiWidth = MobileUI.UIWidth;
				float uiHeight = uiWidth * Screen.height / Mathf.Max(1f, Screen.width);
				Rect canvas = MobileUI.FitRectUI;
				float fitHeight = bounds.Height * uiHeight / Mathf.Max(1f, canvas.height);
				float fitWidth = bounds.Width * uiHeight / Mathf.Max(1f, canvas.width);
				view.OrthoSize = Mathf.Max(fitHeight, fitWidth) * 0.5f * 1.08f;
				view.OrthoSize = Mathf.Clamp(view.OrthoSize, zoomRange.x, zoomRange.y);
				float worldPerUI = view.OrthoSize * 2 / uiHeight;
				Vector2 canvasOffsetUI = canvas.center - new Vector2(uiWidth / 2f, uiHeight / 2f);
				view.Pos = bounds.Centre - canvasOffsetUI * worldPerUI;
				return view;
			}

			// Fit the chip between the top and bottom bars and the open side panels, and centre it there.
			Rect board = DesktopLayout.BoardRectPixels;
			float screenHeight = Mathf.Max(1f, Screen.height);
			float boardFitHeight = bounds.Height * screenHeight / Mathf.Max(1f, board.height);
			float boardFitWidth = bounds.Width * screenHeight / Mathf.Max(1f, board.width);
			view.OrthoSize = Mathf.Max(boardFitHeight, boardFitWidth) * 0.5f * 1.1f;
			view.OrthoSize = Mathf.Clamp(view.OrthoSize, zoomRange.x, zoomRange.y);

			float worldPerPixel = view.OrthoSize * 2 / screenHeight;
			Vector2 boardOffsetPixels = board.center - new Vector2(Screen.width, Screen.height) / 2f;
			view.Pos = bounds.Centre - boardOffsetPixels * worldPerPixel;
			return view;
		}

		public static void NotifyChipNameChanged(string nameNew)
		{
			chipViewStateLookup[nameNew] = activeView;
		}

		public class ViewState
		{
			public float OrthoSize = MobileUI.IsActive ? MobileStartupOrthoSize : StartupOrthoSize;
			public Vector2 Pos = Vector2.zero;
		}
	}
}
