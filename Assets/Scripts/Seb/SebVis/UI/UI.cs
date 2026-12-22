using System;
using System.Collections.Generic;
using System.Text;
using Seb.Helpers;
using Seb.Helpers.InputHandling;
using Seb.Types;
using Seb.Vis.Text.Rendering;
using UnityEngine;
using static Seb.Vis.UI.UILayoutHelper;

namespace Seb.Vis.UI
{
	public static class UI
	{
		public delegate void ScrollViewDrawContentFunc(Vector2 topLeft, float width, bool isLayoutOnly);

		public delegate void ScrollViewDrawElementFunc(Vector2 topLeft, float width, int index, bool isLayoutOnly);

		// Puts a text in the language of the interface. Every text the UI draws goes through it.
		public static Func<string, string> Translate = text => text;

		const string MString = "M";

		// How round the corners of buttons and panels are, in UI units.
		public const float CornerRadius = 0.3f;

		// The canvas is DefaultWidth units wide unless the scope says otherwise (a phone held
		// upright uses fewer units across, so a unit keeps roughly its size on screen).
		public const float DefaultWidth = 100;
		public static float Width => uiScopes.IsInsideScope ? currUIScope.width : DefaultWidth;
		public static float HalfWidth => Width / 2;

		static readonly Scope<BoundsScope> boundsScopes = new();
		static readonly Scope<UIScope> uiScopes = new();
		static readonly Scope<DisabledScope> disabledScopes = new();

		// -- State lookups --
		static readonly Dictionary<UIHandle, InputFieldState> inputFieldStates = new();
		static readonly Dictionary<UIHandle, ButtonState> buttonStates = new();
		static readonly Dictionary<UIHandle, ColourPickerState> colPickerStates = new();
		static readonly Dictionary<UIHandle, ScrollBarState> scrollbarStates = new();
		static readonly Dictionary<UIHandle, WheelSelectorState> wheelSelectorStates = new();
		static readonly Dictionary<UIHandle, bool> checkBoxStates = new();


		// Scroll draw state
		static readonly ScrollViewDrawContentFunc drawScrollContent = DrawScrollContent;
		static ScrollViewDrawElementFunc scollContext_activeScrollDrawElementFunc;
		static int scollContext_activeScrollDrawCount;
		static float scollContext_activeScrollDrawSpacing;

		//
		static int mouseOverUIFrameIndex;

		// Touch scrolling: when enabled, dragging a scroll view's content scrolls it, and buttons
		// inside the content press when the finger lifts without having dragged (instead of on
		// touch down, which would make every swipe press whatever it started on).
		public static bool TouchScrolling;
		static int pointerTrackFrame = -1;
		static Vector2 pointerDownPos;
		static int pointerDownFrame = -1;
		static bool pointerDragged;
		static bool insideScrollContent;
		static int scrollContentVisibleSinceFrame;

		static UIScope currUIScope => uiScopes.CurrentScope;
		static Vector2 canvasBottomLeft => currUIScope.canvasBottomLeft;
		public static float Height => Width * currUIScope.aspect;
		public static float HalfHeight => Height * 0.5f;
		public static Vector2 Centre => new Vector2(Width, Height) * 0.5f;
		public static Vector2 CentreTop => new(Width * 0.5f, Height);
		public static Vector2 CentreBottom => new(Width * 0.5f, 0);
		public static Vector2 TopLeft => new(0, Height);
		public static Vector2 TopRight => new(Width, Height);
		public static Vector2 BottomLeft => new(0, 0);
		public static Vector2 BottomRight => new(Width, 0);

		// Canvas size in screenspace
		static Vector2 canvasSize => currUIScope.canvasSize;
		static Vector2 screenSize => currUIScope.screenSize;
		static float scale => currUIScope.scale; // Scale to go from UISpace to ScreenSpace
		static float invScale => currUIScope.invScale;

		public static Bounds2D PrevBounds { get; private set; }
		static bool forceInteractionDisabled => disabledScopes.IsInsideScope && disabledScopes.CurrentScope.IsDisabled;

		static bool IsRendering =>
			!boundsScopes.IsInsideScope || boundsScopes.CurrentScope.DrawUI;

		public static bool IsMouseOverUIThisFrame => mouseOverUIFrameIndex == Time.frameCount;

		//  --------------------------- UI Scope functions ---------------------------

		// Begin drawing full-screen UI
		public static UIScope CreateUIScope() => CreateUIScope(Vector2.zero, new Vector2(Screen.width, Screen.height), false);

		// Begin drawing UI with fixed aspect ratio. If aspect doesn't match screen aspect, letterboxes can optionally be displayed.
		public static UIScope CreateFixedAspectUIScope(int aspectX = 16, int aspectY = 9, bool drawLetterbox = true)
		{
			Vector2 screenSize = new(Screen.width, Screen.height);
			// Display size is narrower than desired aspect, must add top/bottom bars
			if (Screen.width * aspectY < Screen.height * aspectX)
			{
				float canvasWidth = Screen.width;
				float canvasHeight = canvasWidth * aspectY / aspectX;
				float bottomY = (Screen.height - canvasHeight) / 2f;
				return CreateUIScope(new Vector2(0, bottomY), new Vector2(canvasWidth, canvasHeight), drawLetterbox);
			}
			// Display size is wider than desired aspect, must add left/right bars

			if (Screen.width * aspectY > Screen.height * aspectX)
			{
				float canvasHeight = Screen.height;
				float canvasWidth = canvasHeight * aspectX / aspectY;
				float leftX = (Screen.width - canvasWidth) / 2f;
				return CreateUIScope(new Vector2(leftX, 0), new Vector2(canvasWidth, canvasHeight), drawLetterbox);
			}
			// Display size has desired aspect ratio, no bars required

			return CreateUIScope(Vector2.zero, screenSize, false);
		}

		// Begin drawing full-screen UI that is the given number of units wide
		public static UIScope CreateUIScope(float width) => CreateUIScope(Vector2.zero, new Vector2(Screen.width, Screen.height), false, width);

		// Begin drawing UI with custom size and position on the screen
		public static UIScope CreateUIScope(Vector2 bottomLeft, Vector2 size, bool drawLetterboxes, float width = DefaultWidth)
		{
			TrackPointer();
			UIScope scope = uiScopes.CreateScope();
			scope.width = width;
			scope.canvasBottomLeft = bottomLeft;
			scope.canvasSize = size;
			scope.screenSize = new Vector2(Screen.width, Screen.height);
			scope.scale = size.x / width;
			scope.invScale = 1f / scope.scale;
			scope.drawLetterboxes = drawLetterboxes;
			scope.aspect = size.y / size.x;
			Draw.StartLayer(Vector2.zero, 1, true);

			return scope;
		}

		public static DisabledScope BeginDisabledScope(bool disabled)
		{
			DisabledScope scope = disabledScopes.CreateScope();
			scope.Init(disabled, disabledScopes);
			return scope;
		}

		public static void StartNewLayer()
		{
			Draw.StartLayer(Vector2.zero, 1, true);
		}

		// Creates a scope in which the bounding box of all UI elements is tracked.
		// If draw is set to false, elements will not be rendered; only the bounds will be calculated.
		// Usage: using (UI.CreateBoundsScope(draw = true)) { var bounds = UI.GetCurrentBoundsScope(); }
		public static BoundsScope BeginBoundsScope(bool draw)
		{
			BoundsScope scope = boundsScopes.CreateScope();
			scope.Init(draw);
			return scope;
		}

		public static Draw.MaskScope CreateMaskScopeMinMax(Vector2 maskMin, Vector2 maskMax)
		{
			Vector2 maskMin_ss = UIToScreenSpace(maskMin);
			Vector2 maskMax_ss = UIToScreenSpace(maskMax);

			// Clip new mask to bounds of parent mask
			(Vector2 parentMin_ss, Vector2 parentMax_ss) = Draw.GetActiveMaskMinMax();
			maskMin_ss = Vector2.Max(maskMin_ss, parentMin_ss);
			maskMax_ss = Vector2.Min(maskMax_ss, parentMax_ss);

			return Draw.BeginMaskScope(maskMin_ss, maskMax_ss);
		}

		public static Draw.MaskScope CreateMaskScope(Vector2 centre, Vector2 size) => CreateMaskScopeMinMax(centre - size / 2, centre + size / 2);

		public static Draw.MaskScope CreateMaskScope(Bounds2D bounds) => CreateMaskScopeMinMax(bounds.Min, bounds.Max);

		// Get the bounding box of the current bounds scope.
		// Note: a scope must have been created with CreateBoundsScope()
		public static Bounds2D GetCurrentBoundsScope() => boundsScopes.CurrentScope.GetBounds();

		//  --------------------------- Draw functions ---------------------------

		public static void DrawSlider(Vector2 pos, Vector2 size, Anchor anchor, ref SliderState state)
		{
			Vector2 centre = CalculateCentre(pos, size, anchor);
			(Vector2 centre, Vector2 size) ss = UIToScreenSpace(pos, size);

			Draw.Quad(ss.centre, ss.size, Color.white);


			Vector2 handlePos_ss = Vector2.Lerp(ss.centre + Vector2.left * ss.size.x / 2, ss.centre + Vector2.right * ss.size.x / 2, state.progressT);
			float handleSize_ss = ss.size.y * 1.5f;

			bool mouseOverHandle = InputHelper.MouseInPoint_ScreenSpace(handlePos_ss, handleSize_ss);
			if (InputHelper.IsMouseDownThisFrame(MouseButton.Left) && mouseOverHandle)
			{
				state.handleSelected = true;
			}
			else if (InputHelper.IsMouseUpThisFrame(MouseButton.Left))
			{
				state.handleSelected = false;
			}

			if (state.handleSelected)
			{
				float minX = ss.centre.x - ss.size.x / 2;
				float maxX = ss.centre.x + ss.size.x / 2;
				state.progressT = (InputHelper.MousePos.x - minX) / (maxX - minX);
			}

			Draw.Point(handlePos_ss, handleSize_ss, mouseOverHandle || state.handleSelected ? Color.red : Color.yellow);
			OnFinishedDrawingUIElement(centre, size);
		}


		public static ScrollBarState DrawScrollView(UIHandle scrollID, Vector2 pos, Vector2 size, float spacing, Anchor anchor, ScrollViewTheme theme, ScrollViewDrawElementFunc drawElementFunc, int count)
		{
			scollContext_activeScrollDrawElementFunc = drawElementFunc;
			scollContext_activeScrollDrawCount = count;
			scollContext_activeScrollDrawSpacing = spacing;
			return DrawScrollView(scrollID, pos, size, anchor, theme, drawScrollContent);
		}

		static void TrackPointer()
		{
			if (pointerTrackFrame == Time.frameCount) return;
			pointerTrackFrame = Time.frameCount;

			if (InputHelper.IsMouseDownThisFrame(MouseButton.Left))
			{
				pointerDownPos = InputHelper.MousePos;
				pointerDownFrame = Time.frameCount;
				pointerDragged = false;
			}
			else if (InputHelper.IsMouseHeld(MouseButton.Left))
			{
				float threshold = Mathf.Max(12f, Screen.height * 0.02f);
				if ((InputHelper.MousePos - pointerDownPos).sqrMagnitude > threshold * threshold) pointerDragged = true;
			}
		}

		static bool IsTouchTap(Vector2 centre, Vector2 hitSize)
		{
			// A finger that went down before this list appeared (the tap that opened its menu)
			// must not press a row when it lifts.
			if (!InputHelper.IsMouseUpThisFrame(MouseButton.Left) || pointerDragged || pointerDownFrame < scrollContentVisibleSinceFrame) return false;
			Vector2 offset = pointerDownPos - centre;
			return Mathf.Abs(offset.x) <= hitSize.x / 2 && Mathf.Abs(offset.y) <= hitSize.y / 2;
		}

		static void DrawScrollContent(Vector2 topLeft, float width, bool isLayoutOnly)
		{
			for (int i = 0; i < scollContext_activeScrollDrawCount; i++)
			{
				scollContext_activeScrollDrawElementFunc.Invoke(topLeft, width, i, isLayoutOnly);
				topLeft.y = PrevBounds.Bottom - scollContext_activeScrollDrawSpacing;
			}
		}

		public static ScrollBarState DrawScrollView(UIHandle scrollID, Vector2 pos, Vector2 size, Anchor anchor, ScrollViewTheme theme, ScrollViewDrawContentFunc drawContentFunc)
		{
			ScrollBarState scrollState = GetScrollbarState(scrollID);

			if (IsRendering)
			{
				float padding = theme.padding;
				DrawPanel(pos, size, theme.backgroundCol, anchor);
				Bounds2D bounds = PrevBounds;
				Bounds2D scrollArea = new(bounds.Min + Vector2.one * padding, bounds.Max - Vector2.one * padding + Vector2.left * theme.scrollBarWidth);

				Vector2 buttonTopLeft = scrollArea.TopLeft;
				Bounds2D contentBounds;

				Bounds2D boundsScopeStateBeforeLayoutPas = boundsScopes.IsInsideScope ? GetCurrentBoundsScope() : default;

				using (CreateMaskScopeMinMax(scrollArea.Min, scrollArea.Max))
				{
					// Run the draw content function without actually rendering to first calculate the bounds for scrolling
					contentBounds = DrawContent(false, buttonTopLeft, drawContentFunc, scrollArea);

					float maxScrollOffsetY = Mathf.Max(0, contentBounds.Height - scrollArea.Height);
					scrollState.scrollY = Mathf.Max(0, Mathf.Min(maxScrollOffsetY, scrollState.scrollY));
					if (scrollState.lastDrawnFrame != Time.frameCount - 1 && scrollState.lastDrawnFrame != Time.frameCount) scrollState.visibleSinceFrame = Time.frameCount;
					scrollState.lastDrawnFrame = Time.frameCount;

					bool wasInsideScrollContent = insideScrollContent;
					int prevVisibleSince = scrollContentVisibleSinceFrame;
					insideScrollContent = true;
					scrollContentVisibleSinceFrame = scrollState.visibleSinceFrame;
					DrawContent(true, buttonTopLeft + Vector2.up * scrollState.scrollY, drawContentFunc, scrollArea);
					insideScrollContent = wasInsideScrollContent;
					scrollContentVisibleSinceFrame = prevVisibleSince;
				}

				// Draw scroll bar
				Vector2 scrollbarMin = bounds.BottomRight + Vector2.left * theme.scrollBarWidth;
				Vector2 scrollbarMax = bounds.TopRight;
				Bounds2D scrollbarArea = new(scrollbarMin, scrollbarMax);

				DrawScrollbar(scrollArea, scrollbarArea, contentBounds.Height, theme, scrollID);

				// If in bounds scope, restore its state from before the layout calculations
				if (boundsScopes.TryGetCurrentScope(out BoundsScope b))
				{
					b.Min = boundsScopeStateBeforeLayoutPas.Min;
					b.Max = boundsScopeStateBeforeLayoutPas.Max;
				}
			}

			OnFinishedDrawingUIElement(CalculateCentre(pos, size, anchor), size);
			return scrollState;

			// Draw content (once for layout, once to render)
			static Bounds2D DrawContent(bool draw, Vector2 topLeft, ScrollViewDrawContentFunc drawFunc, Bounds2D scrollArea)
			{
				bool isLayoutPass = !draw;
				using (BeginBoundsScope(draw))
				{
					drawFunc.Invoke(topLeft, scrollArea.Width, isLayoutPass);
					return GetCurrentBoundsScope();
				}
			}
		}

		public static ScrollBarState DrawScrollbar(Bounds2D scrollViewArea, Bounds2D scrollbarArea, float contentHeight, ScrollViewTheme theme, UIHandle id)
		{
			ScrollBarState state = GetScrollbarState(id);

			if (IsRendering)
			{
				// Draw background
				(Vector2 centre, Vector2 size) barArea_ss = UIToScreenSpace(scrollbarArea.Centre, scrollbarArea.Size);
				Draw.Quad(barArea_ss.centre, barArea_ss.size, theme.scrollBarColBackground);

				float scrollT = contentHeight < scrollViewArea.Height ? 0 : state.scrollY / (contentHeight - scrollViewArea.Height);

				// ContentOverflow: 1 if all content fits within the scroll area. Values greater than 1 indicate how much
				// taller the area would need to be to fit the content. For example, 1.5 would mean it has be 1.5x taller.
				float contentOverflow = scrollViewArea.Height >= contentHeight ? 1 : contentHeight / scrollViewArea.Height;
				float scrollBarHeight = scrollbarArea.Height / contentOverflow;

				float scrollHandleTopAtMaxScroll = scrollbarArea.Bottom + scrollBarHeight; // y pos (top) of scroll handle if it were scrolled fully down
				float scrollHandleTop = Mathf.Lerp(scrollbarArea.Top, scrollHandleTopAtMaxScroll, scrollT);
				Color scrollBarCol = contentOverflow > 1 ? theme.scrollBarColNormal : theme.scrollBarColInactive;

				Vector2 scrollbarSize = new(scrollbarArea.Width, scrollBarHeight);
				Vector2 scrollbarCentre = CalculateCentre(new Vector2(scrollbarArea.Left, scrollHandleTop), scrollbarSize, Anchor.TopLeft);
				(Vector2 centre, Vector2 size) scrollbar_ss = UIToScreenSpace(scrollbarCentre, scrollbarSize);

				// -- Handle input --
				bool mouseOverScrollbarArea = InputHelper.MouseInBounds_ScreenSpace(barArea_ss.centre, barArea_ss.size);
				bool mouseOverScrollbar = InputHelper.MouseInBounds_ScreenSpace(scrollbar_ss.centre, scrollbar_ss.size);

				if (InputHelper.IsMouseUpThisFrame(MouseButton.Left) || InputHelper.IsKeyDownThisFrame(KeyCode.Escape))
				{
					state.isDragging = false;
				}

				if (mouseOverScrollbarArea && contentOverflow > 1)
				{
					if (mouseOverScrollbar) scrollBarCol = theme.scrollBarColHover;
					if (InputHelper.IsMouseDownThisFrame(MouseButton.Left))
					{
						state.isDragging = true;
						state.dragScrollOffset = mouseOverScrollbar ? InputHelper.MousePos.y - scrollbar_ss.centre.y : 0;
					}
				}

				if (state.isDragging)
				{
					scrollBarCol = theme.scrollBarColPressed;
					float inputPosMin = barArea_ss.centre.y - barArea_ss.size.y / 2 + scrollbar_ss.size.y / 2;
					float inputPosMax = barArea_ss.centre.y + barArea_ss.size.y / 2 - scrollbar_ss.size.y / 2;
					state.scrollY = (1 - Mathf.InverseLerp(inputPosMin, inputPosMax, InputHelper.MousePos.y - state.dragScrollOffset)) * (contentHeight - scrollViewArea.Height);
				}
				else if (contentOverflow > 1)
				{
					if (TouchScrolling) TouchScrollContent(state, scrollViewArea, contentHeight);

					const float scrollSensitivity = 1.8f;
					Bounds2D wheelScrollableBounds = Bounds2D.Grow(scrollViewArea, scrollbarArea);
					(Vector2 centre, Vector2 size) scrollableBounds_ss = UIToScreenSpace(wheelScrollableBounds.Centre, wheelScrollableBounds.Size);
					bool mouseOverScrollView = InputHelper.MouseInBounds_ScreenSpace(scrollableBounds_ss.centre, scrollableBounds_ss.size);
					if (mouseOverScrollView || mouseOverScrollbarArea)
					{
						state.scrollY += InputHelper.MouseScrollDelta.y * -scrollSensitivity;
					}
				}

				Draw.RoundedQuad(scrollbar_ss.centre, scrollbar_ss.size, CornerRadius * scale, scrollBarCol);
			}

			OnFinishedDrawingUIElement(scrollbarArea.Centre, scrollbarArea.Size);
			return state;
		}

		// Scrolls while a finger that went down on the content drags it.
		static void TouchScrollContent(ScrollBarState state, Bounds2D scrollViewArea, float contentHeight)
		{
			if (InputHelper.IsMouseDownThisFrame(MouseButton.Left))
			{
				(Vector2 centre, Vector2 size) area_ss = UIToScreenSpace(scrollViewArea.Centre, scrollViewArea.Size);
				state.isTouchScrolling = InputHelper.MouseInBounds_ScreenSpace(area_ss.centre, area_ss.size) && Draw.IsPointInsideActiveMask(InputHelper.MousePos);
				state.touchStartScrollY = state.scrollY;
			}

			if (!state.isTouchScrolling) return;
			if (!InputHelper.IsMouseHeld(MouseButton.Left))
			{
				state.isTouchScrolling = false;
				return;
			}

			if (pointerDragged)
			{
				// Finger up moves the content up, the same as scrolling down.
				float delta = (InputHelper.MousePos.y - pointerDownPos.y) / scale;
				state.scrollY = Mathf.Clamp(state.touchStartScrollY + delta, 0, Mathf.Max(0, contentHeight - scrollViewArea.Height));
			}
		}

		public static void DrawText(string text, FontType font, float fontSize, Vector2 pos, Anchor anchor, Color col) => DrawTextAsIs(Translate(text), font, fontSize, pos, anchor, col);

		// For what people wrote, which is never translated.
		public static void DrawTextAsIs(string text, FontType font, float fontSize, Vector2 pos, Anchor anchor, Color col)
		{
			if (IsRendering)
			{
				Draw.Text(font, text, fontSize * scale, UIToScreenSpace(pos), anchor, col);
			}

			TextRenderer.BoundingBox bounds = Draw.CalculateTextBounds(text.AsSpan(), font, fontSize, pos, anchor);
			OnFinishedDrawingUIElement(bounds.Centre, bounds.Size);
		}

		public static Vector2 CalculateTextSize(string text, float fontSize, FontType font) => Draw.CalculateTextBoundsSize(Translate(text).AsSpan(), fontSize, font);

		public static Vector2 CalculateTextSize(ReadOnlySpan<char> text, float fontSize, FontType font) => Draw.CalculateTextBoundsSize(text, fontSize, font);

		public enum InputKind
		{
			Line,
			Password, // shown as dots, and never copied to the clipboard
			Paragraph // wraps, and Enter starts a new line
		}

		public static InputFieldState InputField(UIHandle id, InputFieldTheme theme, Vector2 pos, Vector2 size, string defaultText, Anchor anchor, float textPad, Func<string, bool> validation = null, bool forceFocus = false, InputKind kind = InputKind.Line)
		{
			InputFieldState state = GetInputFieldState(id);

			Vector2 centre = CalculateCentre(pos, size, anchor);
			(Vector2 centre, Vector2 size) ss = UIToScreenSpace(centre, size);
			float lineHeight = theme.fontSize * 1.5f;
			int visibleLines = Mathf.Max(1, Mathf.FloorToInt((size.y - textPad) / lineHeight));
			List<(int start, int end)> lines = null; // of a paragraph
			MobileKeyboardMode keyboardMode = kind switch
			{
				InputKind.Password => MobileKeyboardMode.Password,
				InputKind.Paragraph => MobileKeyboardMode.Paragraph,
				_ => MobileKeyboardMode.Text
			};

			if (IsRendering)
			{
				Vector2 textCentreLeft_ss = ss.centre + Vector2.right * (-ss.size.x / 2 + textPad * scale);
				if (kind == InputKind.Paragraph) lines = WrapField(state.text);
				Draw.Quad(ss.centre, ss.size, theme.bgCol);

				// Focus input
				bool mouseInBounds = PointerInTouchableBounds(ss.centre, ss.size);

				// In a touch-scrolled list a field focuses when tapped, so a swipe over the list
				// scrolls it instead of opening the keyboard on whichever row it started on.
				bool focusOnTap = TouchScrolling && insideScrollContent;
				if (focusOnTap)
				{
					if (InputHelper.IsMouseDownThisFrame(MouseButton.Left) && !mouseInBounds) state.SetFocus(false);
					state.isMouseDownInBounds = false;
					if (IsTouchTap(ss.centre, MobileInputBridge.ExpandTouchHitSize(ss.size)) && mouseInBounds)
					{
						state.SetFocus(true);
						state.SetCursorIndex(CharIndexBeforeMouse(textCentreLeft_ss.x, lines), false);
						OpenMobileKeyboard();
					}
				}
				else if (InputHelper.IsMouseDownThisFrame(MouseButton.Left))
				{
					// A field that takes the focus back below keeps its selection too, e.g. when the
					// click that opened its popup is still this frame's click.
					bool keepSelection = forceFocus && state.isSelecting;
					state.SetFocus(mouseInBounds);
					state.isSelecting |= keepSelection;
					state.isMouseDownInBounds = mouseInBounds;

					// Set caret pos based on pointer position and explicitly open the Android keyboard.
					if (mouseInBounds)
					{
						state.SetCursorIndex(CharIndexBeforeMouse(textCentreLeft_ss.x, lines), InputHelper.ShiftIsHeld);
						OpenMobileKeyboard();
					}
				}

				// Hold-drag left mouse to select
				if (state.focused && InputHelper.IsMouseHeld(MouseButton.Left) && state.isMouseDownInBounds)
				{
					state.SetCursorIndex(CharIndexBeforeMouse(textCentreLeft_ss.x, lines), true);
				}

				if (forceFocus && !state.focused)
				{
					state.SetFocus(true);
					OpenMobileKeyboard();
				}

				// Draw focus outline and update text
				if (state.focused)
				{
					MobileInputBridge.NotifyTextFocus(state, keyboardMode);
					if (MobileInputBridge.TryConsumeKeyboardState(
						state,
						ref state.mobileKeyboardRevision,
						out string mobileText,
						out int mobileSelectionStart,
						out int mobileSelectionLength) &&
					    !state.TryApplyMobileKeyboardState(mobileText, mobileSelectionStart, mobileSelectionLength, validation))
					{
						MobileInputBridge.SynchronizeKeyboardState(
							state,
							state.text,
							state.SelectionMinIndex,
							state.SelectionMaxIndex - state.SelectionMinIndex);
					}
					const float outlineWidth = 0.05f;
					Draw.QuadOutline(ss.centre, ss.size, outlineWidth * scale, theme.focusBorderCol);
					bool newLine = kind == InputKind.Paragraph && KeyboardPressed();
					foreach (char c in InputHelper.InputStringThisFrame)
					{
						// Enter is among the characters, so a line ends where it was pressed even
						// if more was typed in the same frame.
						if (c is '\n' or '\r' && kind == InputKind.Paragraph)
						{
							state.TryInsertText("\n", validation);
							newLine = false;
							continue;
						}

						bool invalidChar = char.IsControl(c) || char.IsSurrogate(c) || char.GetUnicodeCategory(c) == System.Globalization.UnicodeCategory.Format || char.GetUnicodeCategory(c) == System.Globalization.UnicodeCategory.PrivateUse;
						if (invalidChar) continue;
						state.TryInsertText(c + "", validation);
					}

					if (newLine) state.TryInsertText("\n", validation);

					// Paste from clipboard
					if (InputHelper.CtrlIsHeld && InputHelper.IsKeyDownThisFrame(KeyCode.V))
					{
						string pasted = (InputHelper.GetClipboardContents() ?? string.Empty).Replace("\r\n", "\n").Replace('\t', ' ');
						state.TryInsertText(kind == InputKind.Paragraph ? pasted : pasted.Trim('\n').Replace('\n', ' '), validation);
					}

					if (state.text.Length > 0)
					{
						// Backspace / delete
						if (CanTrigger(ref state.backspaceTrigger, KeyCode.Backspace))
						{
							int charDeleteCount = InputHelper.CtrlIsHeld ? state.text.Length : 1; // delete all if ctrl is held
							for (int i = 0; i < charDeleteCount; i++)
							{
								state.Delete(true, validation);
							}
						}
						else if (CanTrigger(ref state.deleteTrigger, KeyCode.Delete))
						{
							state.Delete(false, validation);
						}

						// Arrow keys
						bool select = InputHelper.ShiftIsHeld;
						bool leftArrow = CanTrigger(ref state.arrowKeyTrigger, KeyCode.LeftArrow);
						bool rightArrow = CanTrigger(ref state.arrowKeyTrigger, KeyCode.RightArrow);
						bool jumpToPrevWordStart = InputHelper.CtrlIsHeld && leftArrow;
						bool jumpToNextWordEnd = InputHelper.CtrlIsHeld && rightArrow;
						bool jumpToStart = InputHelper.IsKeyDownThisFrame(KeyCode.UpArrow) || InputHelper.IsKeyDownThisFrame(KeyCode.PageUp) || InputHelper.IsKeyDownThisFrame(KeyCode.Home) || (jumpToPrevWordStart && InputHelper.AltIsHeld);
						bool jumpToEnd = InputHelper.IsKeyDownThisFrame(KeyCode.DownArrow) || InputHelper.IsKeyDownThisFrame(KeyCode.PageDown) || InputHelper.IsKeyDownThisFrame(KeyCode.End) || (jumpToNextWordEnd && InputHelper.AltIsHeld);

						if (lines != null && InputHelper.IsKeyDownThisFrame(KeyCode.UpArrow)) MoveLine(-1, select);
						else if (lines != null && InputHelper.IsKeyDownThisFrame(KeyCode.DownArrow)) MoveLine(1, select);
						else if (jumpToStart) state.SetCursorIndex(0, select);
						else if (jumpToEnd) state.SetCursorIndex(state.text.Length, select);
						else if (jumpToNextWordEnd) state.SetCursorIndex(state.NextWordEndIndex(), select);
						else if (jumpToPrevWordStart) state.SetCursorIndex(state.PrevWordIndex(), select);
						else if (leftArrow) state.DecrementCursor(select);
						else if (rightArrow) state.IncrementCursor(select);

						bool copyTriggered = InputHelper.CtrlIsHeld && InputHelper.IsKeyDownThisFrame(KeyCode.C);
						bool cutTriggered = InputHelper.CtrlIsHeld && InputHelper.IsKeyDownThisFrame(KeyCode.X);

						// Copy selected text (or all text if nothing selected)
						if ((copyTriggered || cutTriggered) && kind != InputKind.Password)
						{
							string copyText = state.text;
							if (state.isSelecting) copyText = state.text.AsSpan(state.SelectionMinIndex, state.SelectionMaxIndex - state.SelectionMinIndex).ToString();
							InputHelper.CopyToClipboard(copyText);

							if (cutTriggered)
							{
								if (state.isSelecting) state.Delete(true, validation);
								else state.ClearText();
							}
						}

						// Select all
						if (InputHelper.CtrlIsHeld && InputHelper.IsKeyDownThisFrame(KeyCode.A)) state.SelectAll();
					}
				}

				// Draw text
				if (kind == InputKind.Paragraph) DrawParagraph();
				else using (CreateMaskScope(centre, size))
				{
					float fontSize_ss = theme.fontSize * scale;
					bool showDefaultText = string.IsNullOrEmpty(state.text) || !Application.isPlaying;
					string displayString = showDefaultText ? Translate(defaultText) : kind == InputKind.Password ? new string('\u2022', state.text.Length) : state.text;

					Color textCol = showDefaultText ? theme.defaultTextCol : theme.textCol;
					Draw.Text(theme.font, displayString, fontSize_ss, textCentreLeft_ss, Anchor.TextCentreLeft, textCol);

					if (Application.isPlaying)
					{
						Vector2 boundsSizeUpToCaret = Draw.CalculateTextBoundsSize(displayString.AsSpan(0, state.cursorBeforeCharIndex), theme.fontSize, theme.font);

						// Draw selection box
						if (state.isSelecting)
						{
							Vector2 boundsSizeUpToSelect = Draw.CalculateTextBoundsSize(displayString.AsSpan(0, state.selectionStartIndex), theme.fontSize, theme.font);
							Color col = new(0.2f, 0.6f, 1, 0.5f);
							float startX = textCentreLeft_ss.x + boundsSizeUpToCaret.x * scale;
							float endX = textCentreLeft_ss.x + boundsSizeUpToSelect.x * scale;
							if (startX > endX)
							{
								(startX, endX) = (endX, startX);
							}

							Vector2 c = new((endX + startX) / 2, textCentreLeft_ss.y);
							Vector2 s = new(endX - startX, theme.fontSize * 1.2f * scale);
							Draw.Quad(c, s, col);
						}

						// Draw caret
						const float blinkDuration = 0.5f;
						if (state.focused && (int)((Time.time - state.lastInputTime) / blinkDuration) % 2 == 0)
						{
							Vector2 caretTextBoundsTest = Draw.CalculateTextBoundsSize("Mj", theme.fontSize, theme.font);
							float caretOffset = 1 * 0.075f * (state.cursorBeforeCharIndex == 0 ? -1 : 1);
							Vector2 caretPos_ss = textCentreLeft_ss + Vector2.right * ((boundsSizeUpToCaret.x + caretOffset) * scale);
							Vector2 caretSize = new(0.125f * theme.fontSize, caretTextBoundsTest.y * 1.2f);
							Draw.Quad(caretPos_ss, caretSize * scale, theme.textCol);
						}
					}
				}
			}

			OnFinishedDrawingUIElement(centre, size);
			return state;

			void OpenMobileKeyboard()
			{
				MobileInputBridge.RequestKeyboard(
					state,
					keyboardMode,
					state.text,
					state.SelectionMinIndex,
					state.SelectionMaxIndex - state.SelectionMinIndex);
			}

			static bool CanTrigger(ref InputFieldState.TriggerState triggerState, KeyCode key)
			{
				if (InputHelper.IsKeyDownThisFrame(key)) triggerState.lastManualTime = Time.time;

				if (InputHelper.IsKeyDownThisFrame(key) || (InputHelper.IsKeyHeld(key) && CanAutoTrigger(triggerState)))
				{
					triggerState.lastAutoTiggerTime = Time.time;
					return true;
				}

				return false;
			}

			static bool CanAutoTrigger(InputFieldState.TriggerState triggerState)
			{
				const float autoTriggerStartDelay = 0.5f;
				const float autoTriggerRepeatDelay = 0.04f;
				bool initialDelayOver = Time.time - triggerState.lastManualTime > autoTriggerStartDelay;
				bool canRepeat = Time.time - triggerState.lastAutoTiggerTime > autoTriggerRepeatDelay;
				return initialDelayOver && canRepeat;
			}

			// ---- A field of several lines ----

			// Where each line of the text starts and ends, broken between words.
			List<(int start, int end)> WrapField(string text)
			{
				float room = size.x - textPad * 2;
				List<(int, int)> found = new();
				int start = 0;
				int space = -1; // the last place to break this line at
				for (int i = 0; i < text.Length; i++)
				{
					if (text[i] == '\n')
					{
						found.Add((start, i));
						start = i + 1;
						space = -1;
						continue;
					}

					if (text[i] == ' ') space = i;
					if (i == start || Draw.CalculateTextBoundsSize(text.AsSpan(start, i + 1 - start), theme.fontSize, theme.font).x <= room) continue;
					int end = space > start ? space + 1 : i;
					found.Add((start, end));
					start = end;
					space = -1;
				}

				found.Add((start, text.Length));
				return found;
			}

			int LineOfCursor()
			{
				for (int i = lines.Count - 1; i > 0; i--)
				{
					if (state.cursorBeforeCharIndex >= lines[i].start) return i;
				}

				return 0;
			}

			// The first line shown: the cursor's line is always in sight.
			int FirstLine() => Mathf.Clamp(LineOfCursor() - visibleLines + 1, 0, Mathf.Max(0, lines.Count - visibleLines));

			void MoveLine(int step, bool select)
			{
				int line = LineOfCursor();
				int target = line + step;
				if (target < 0) state.SetCursorIndex(0, select);
				else if (target >= lines.Count) state.SetCursorIndex(state.text.Length, select);
				else state.SetCursorIndex(Mathf.Min(lines[target].start + state.cursorBeforeCharIndex - lines[line].start, LastInLine(target)), select);
			}

			// The cursor after a broken line's last character belongs to the next line.
			int LastInLine(int line) => line + 1 < lines.Count && lines[line + 1].start == lines[line].end ? Mathf.Max(lines[line].start, lines[line].end - 1) : lines[line].end;

			Vector2 LineLeft_ss(int row) => ss.centre + new Vector2(-ss.size.x / 2 + textPad * scale, ss.size.y / 2 - (textPad * 0.5f + lineHeight * (row + 0.5f)) * scale);

			float WidthTo(int line, int index) => Draw.CalculateTextBoundsSize(state.text.AsSpan(lines[line].start, Mathf.Clamp(index - lines[line].start, 0, lines[line].end - lines[line].start)), theme.fontSize, theme.font).x;

			void DrawParagraph()
			{
				lines = WrapField(state.text); // the text may have changed in this frame
				using (CreateMaskScope(centre, size))
				{
					if (state.text.Length == 0)
					{
						Draw.Text(theme.font, Translate(defaultText), theme.fontSize * scale, LineLeft_ss(0), Anchor.TextCentreLeft, theme.defaultTextCol);
					}

					int first = FirstLine();
					for (int row = 0; row < visibleLines && first + row < lines.Count; row++)
					{
						int line = first + row;
						(int start, int end) = lines[line];
						Vector2 left = LineLeft_ss(row);
						if (state.isSelecting && state.SelectionMaxIndex > start && state.SelectionMinIndex <= end)
						{
							float from = WidthTo(line, state.SelectionMinIndex);
							float to = WidthTo(line, state.SelectionMaxIndex) + (state.SelectionMaxIndex > end ? 0.3f : 0);
							Draw.Quad(left + Vector2.right * ((from + to) / 2 * scale), new Vector2(to - from, lineHeight) * scale, new Color(0.2f, 0.6f, 1, 0.5f));
						}

						if (end > start) Draw.Text(theme.font, state.text.Substring(start, end - start), theme.fontSize * scale, left, Anchor.TextCentreLeft, theme.textCol);
					}

					if (!state.focused || (int)((Time.time - state.lastInputTime) / 0.5f) % 2 != 0) return;
					int cursorLine = LineOfCursor();
					Vector2 caret = LineLeft_ss(cursorLine - first) + Vector2.right * ((WidthTo(cursorLine, state.cursorBeforeCharIndex) + 0.05f) * scale);
					Draw.Quad(caret, new Vector2(0.125f, 1.2f) * (theme.fontSize * scale), theme.textCol);
				}
			}

			int CharIndexBeforeMouse(float textLeft, List<(int start, int end)> wrapped)
			{
				if (wrapped != null)
				{
					float down = (ss.centre.y + ss.size.y / 2 - InputHelper.MousePos.y) / scale - textPad * 0.5f;
					int line = Mathf.Clamp(FirstLine() + Mathf.FloorToInt(down / lineHeight), 0, wrapped.Count - 1);
					float width = WidthTo(line, wrapped[line].end) * scale;
					float across = Mathf.InverseLerp(textLeft, textLeft + width, InputHelper.MousePos.x);
					return Mathf.Min(wrapped[line].start + Mathf.RoundToInt(across * (wrapped[line].end - wrapped[line].start)), LastInLine(line));
				}

				//  (note: currently assumes monospaced)
				float textBoundsWidth = Draw.CalculateTextBoundsSize(state.text, theme.fontSize, theme.font).x;
				float textRight = textLeft + textBoundsWidth * scale;
				float t = Mathf.InverseLerp(textLeft, textRight, InputHelper.MousePos.x);
				return Mathf.RoundToInt(t * state.text.Length);
			}
		}

		// Reserve spot in the drawing order for a panel. Returns an ID which can be used
		// to modify its properties (position, size, colour etc) at a later point.
		public static Draw.ID ReservePanel() => Draw.ReserveQuad();

		public static void ModifyPanel(Draw.ID id, Vector2 pos, Vector2 size, Color col, Anchor anchor = Anchor.Centre)
		{
			Vector2 centre = CalculateCentre(pos, size, anchor);
			(Vector2 centre, Vector2 size) ss = UIToScreenSpace(centre, size);
			Draw.ModifyQuad(id, ss.centre, ss.size, col);
			OnFinishedDrawingUIElement(centre, size);
		}

		public static void ModifyPanel(Draw.ID id, Bounds2D bounds, Color col)
		{
			Vector2 centre = bounds.Centre;
			Vector2 size = bounds.Size;
			(Vector2 centre, Vector2 size) ss = UIToScreenSpace(centre, size);
			Draw.ModifyQuad(id, ss.centre, ss.size, col);
			OnFinishedDrawingUIElement(centre, size);
		}

		public static void DrawPanel(Bounds2D bounds, Color col)
		{
			DrawPanel(bounds.Centre, bounds.Size, col);
		}

		public static void DrawFullscreenPanel(Color col)
		{
			DrawPanel(Vector2.zero, new Vector2(Width, Height), col, Anchor.BottomLeft);
		}

		public static void DrawPanel(Vector2 pos, Vector2 size, Color col, Anchor anchor = Anchor.Centre)
		{
			Vector2 centre = CalculateCentre(pos, size, anchor);

			if (IsRendering)
			{
				(Vector2 centre, Vector2 size) ss = UIToScreenSpace(centre, size);
				Draw.Quad(ss.centre, ss.size, col);
			}

			OnFinishedDrawingUIElement(centre, size);
		}

		// A panel with rounded corners (square ones if the colour is see-through).
		public static void DrawRoundedPanel(Vector2 pos, Vector2 size, Color col, Anchor anchor = Anchor.Centre, float radius = CornerRadius)
		{
			Vector2 centre = CalculateCentre(pos, size, anchor);

			if (IsRendering)
			{
				(Vector2 centre, Vector2 size) ss = UIToScreenSpace(centre, size);
				Draw.RoundedQuad(ss.centre, ss.size, radius * scale, col);
			}

			OnFinishedDrawingUIElement(centre, size);
		}

		// A picture that fills the given area; what does not fit its shape is cut off evenly.
		public static void DrawPicture(Texture texture, Vector2 pos, Vector2 size, Anchor anchor = Anchor.Centre)
		{
			Vector2 centre = CalculateCentre(pos, size, anchor);

			if (IsRendering && texture != null)
			{
				float across = size.x / size.y * texture.height / texture.width; // the visible part of its width
				Vector2 part = across <= 1 ? new Vector2(across, 1) : new Vector2(1, 1 / across);
				(Vector2 centre, Vector2 size) ss = UIToScreenSpace(centre, size);
				Draw.Picture(texture, ss.centre, ss.size, new Rect((Vector2.one - part) / 2, part), Color.white);
			}

			OnFinishedDrawingUIElement(centre, size);
		}

		public static void DrawLine(Vector2 a, Vector2 b, float thickness, Color col)
		{
			if (IsRendering)
			{
				Draw.Line(UIToScreenSpace(a), UIToScreenSpace(b), thickness * scale, col);
			}
		}

		public static void DrawTriangle(Vector2 a, Vector2 b, Vector2 c, Color col)
		{
			if (IsRendering)
			{
				Draw.Triangle(UIToScreenSpace(a), UIToScreenSpace(b), UIToScreenSpace(c), col);
			}
		}

		public static void DrawCircle(Vector2 pos, float radius, Color col, Anchor anchor = Anchor.Centre)
		{
			Vector2 size = Vector2.one * radius;
			Vector2 centre = CalculateCentre(pos, size, anchor);

			if (IsRendering)
			{
				(Vector2 centre, Vector2 size) ss = UIToScreenSpace(centre, size);
				Draw.Point(ss.centre, ss.size.x, col);
			}

			OnFinishedDrawingUIElement(centre, size);
		}

		public static Color DrawColourPicker(UIHandle id, Vector2 pos, float width, Anchor anchor = Anchor.Centre)
		{
			Color colRgb = Color.magenta;
			ColourPickerState state = GetColourPickerState(id);
			Vector2 centre = CalculateCentre(pos, Vector2.one * width, anchor);

			// Calculate width and spacing of hue bar
			float hueBarWidth = width / 10;
			float hueBarSpacing = hueBarWidth / 3;

			// Calculate size and centre of sat-val square
			float satValWidth = width - (hueBarWidth + hueBarSpacing);
			Vector2 satValSize = Vector2.one * satValWidth;
			Vector2 satValCentre = CalculateCentre(centre + new Vector2(-width, width) / 2, satValSize, Anchor.TopLeft);
			// Calculate hue bar position
			Vector2 hueBarSize = new(hueBarWidth, satValSize.y);
			Vector2 hueCentre = CalculateCentre(centre + new Vector2(width, width) / 2, hueBarSize, Anchor.TopRight);
			// Calculate element bounds
			Vector2 elementLeft = satValCentre + Vector2.left * satValWidth / 2;
			Vector2 elementRight = hueCentre + Vector2.right * hueBarWidth / 2;
			Vector2 elementCentre = (elementLeft + elementRight) / 2;
			Vector2 elementSize = new(elementRight.x - elementLeft.x, satValSize.y);

			if (IsRendering)
			{
				(Vector2 centre, Vector2 size) hue_ss = UIToScreenSpace(hueCentre, hueBarSize);
				(Vector2 centre, Vector2 size) satVal_ss = UIToScreenSpace(satValCentre, satValSize);

				// Draw satval and hue bar
				Draw.SatValQuad(satVal_ss.centre, satVal_ss.size, state.hue);
				Draw.HueQuad(hue_ss.centre, hue_ss.size);

				// Draw hue handle
				float hueTopY_ss = hue_ss.centre.y + hue_ss.size.y / 2;
				float hueBottomY_ss = hue_ss.centre.y - hue_ss.size.y / 2;


				float hueHandleY_ss = Mathf.Lerp(hueBottomY_ss, hueTopY_ss, state.hue);
				Vector2 hueHandlePos_ss = new(hue_ss.centre.x, hueHandleY_ss);
				Vector2 hueHandleSize_ss = new(hue_ss.size.x * 1.1f, hue_ss.size.x * 0.5f);
				Draw.Quad(hueHandlePos_ss, hueHandleSize_ss, Color.white);

				// Hue mouse input
				bool mouseOverHueBounds = InputHelper.MouseInBounds_ScreenSpace(hue_ss.centre, hue_ss.size);
				bool mouseOverHueHandle = InputHelper.MouseInBounds_ScreenSpace(hueHandlePos_ss, hueHandleSize_ss);

				if (InputHelper.IsMouseDownThisFrame(MouseButton.Left) && (mouseOverHueBounds || mouseOverHueHandle))
				{
					state.hueHandleSelected = true;
				}

				if (state.hueHandleSelected)
				{
					state.hue = Remap01(hueBottomY_ss, hueTopY_ss, InputHelper.MousePos.y);
				}

				// Draw sat-val handle
				Vector2 satValBottomLeft_ss = satVal_ss.centre - satVal_ss.size / 2;
				Vector2 satValTopRight_ss = satVal_ss.centre + satVal_ss.size / 2;
				float satPos_ss = Mathf.Lerp(satValBottomLeft_ss.x, satValTopRight_ss.x, state.sat);
				float valPos_ss = Mathf.Lerp(satValBottomLeft_ss.y, satValTopRight_ss.y, state.val);


				Vector2 satValHandlePos_ss = new(satPos_ss, valPos_ss);
				float satValHandleRadius_ss = hueHandleSize_ss.y * 0.5f;
				float satValHandleRadiusOutline_ss = satValHandleRadius_ss + 0.2f * scale;
				colRgb = state.GetRGB();
				Color handleOutlineCol = ColHelper.ShouldUseBlackText(colRgb) ? Color.black : Color.white;
				Draw.Point(satValHandlePos_ss, satValHandleRadiusOutline_ss, handleOutlineCol);
				Draw.Point(satValHandlePos_ss, satValHandleRadius_ss, colRgb);

				// Sat-val mouse input
				bool mouseOverSatValBounds = InputHelper.MouseInBounds_ScreenSpace(satVal_ss.centre, satVal_ss.size);
				bool mouseOverSatValHandle = InputHelper.MouseInPoint_ScreenSpace(satValHandlePos_ss, satValHandleRadiusOutline_ss);
				if (InputHelper.IsMouseDownThisFrame(MouseButton.Left) && (mouseOverSatValBounds || mouseOverSatValHandle))
				{
					state.satValHandleSelected = true;
				}

				if (state.satValHandleSelected)
				{
					state.sat = Remap01(satValBottomLeft_ss.x, satValTopRight_ss.x, InputHelper.MousePos.x);
					state.val = Remap01(satValBottomLeft_ss.y, satValTopRight_ss.y, InputHelper.MousePos.y);
				}

				// Mouse up input
				if (InputHelper.IsMouseUpThisFrame(MouseButton.Left))
				{
					state.hueHandleSelected = false;
					state.satValHandleSelected = false;
				}
			}


			OnFinishedDrawingUIElement(elementCentre, elementSize);
			return colRgb;
		}

		public static void TextWithBackground(Vector2 pos, Vector2 size, Anchor anchor, string text, FontType font, float fontSize, Color textCol, Color backgroundCol)
		{
			Vector2 centre = CalculateCentre(pos, size, anchor);
			if (IsRendering)
			{
				DrawPanel(centre, size, backgroundCol);
				DrawText(text, font, fontSize, centre, Anchor.Centre, textCol);
			}

			OnFinishedDrawingUIElement(centre, size);
		}

		public static bool Button(string text, ButtonTheme theme, Vector2 pos, bool enabled = true, Anchor anchor = Anchor.Centre) => Button(text, theme, pos, Vector2.zero, true, true, enabled, anchor);

		public static bool Button(string text, ButtonTheme theme, Vector2 pos, Vector2 size, bool enabled = true, bool fitToText = true, Anchor anchor = Anchor.Centre) => Button(text, theme, pos, size, enabled, fitToText, fitToText, anchor);

		public static bool Button(string text, ButtonTheme theme, Vector2 pos, Vector2 size, bool enabled, bool fitTextX, bool fitTextY, Anchor anchor = Anchor.Centre, bool leftAlignText = false, float textOffsetX = 0, bool ignoreInputs = false, bool expandTouchTarget = true)
		{
			enabled &= !forceInteractionDisabled;

			// --- Calculate centre and size in screen space ---
			// Optionally resize button to fit text (given size is treated as padding in this case; text assumed single line)
			if (fitTextX || fitTextY)
			{
				float minSizeX = CalculateTextSize(text, theme.fontSize, theme.font).x;
				float minSizeY = Draw.CalculateTextBoundsSize(MString.AsSpan(), theme.fontSize, theme.font).y;
				float padX = minSizeY * theme.paddingScale.x;
				float padY = minSizeY * theme.paddingScale.y;
				if (fitTextX) size.x += minSizeX + padX;
				if (fitTextY) size.y += minSizeY + padY;
			}

			Vector2 centre = CalculateCentre(pos, size, anchor);
			(Vector2 centre, Vector2 size) ss = UIToScreenSpace(centre, size);
			bool buttonPressedThisFrame = false;

			if (IsRendering)
			{
				// A text longer than its button (a translation, say) is drawn smaller to fit.
				float fontSize = theme.fontSize;
				if (!fitTextX && size.x > 0 && !string.IsNullOrEmpty(text))
				{
					float room = size.x - theme.fontSize * 0.8f - Mathf.Abs(textOffsetX) * 2;
					float textWidth = CalculateTextSize(text, fontSize, theme.font).x;
					if (textWidth > room && room > 0) fontSize *= Mathf.Max(0.6f, room / textWidth);
				}

				float fontSize_ss = fontSize * scale;

				// --- Handle interaction ---
				bool mouseInsideMask = Draw.IsPointInsideActiveMask(InputHelper.MousePos) && !ignoreInputs;
				bool mouseOver = mouseInsideMask && PointerInTouchableBounds(ss.centre, ss.size, expandTouchTarget);
				bool mouseIsDown = InputHelper.IsMouseHeld(MouseButton.Left);

				bool hasKeyboardFocus = enabled && !ignoreInputs && TakeKeyboardFocus(ss.centre);
				if (hasKeyboardFocus && KeyboardPressed()) buttonPressedThisFrame = true;

				if (mouseOver && enabled)
				{
					buttonPressedThisFrame |= TouchScrolling && insideScrollContent
						? IsTouchTap(ss.centre, expandTouchTarget ? MobileInputBridge.ExpandTouchHitSize(ss.size) : ss.size)
						: InputHelper.IsMouseDownThisFrame(MouseButton.Left);
				}

				// --- Draw ---
				Color buttonCol = theme.buttonCols.GetCol(mouseOver && MobileInputBridge.PointerHovering, mouseIsDown, enabled);
				Draw.RoundedQuad(ss.centre, ss.size, CornerRadius * scale, buttonCol);

				Color textCol = theme.textCols.GetCol(mouseOver && MobileInputBridge.PointerHovering, mouseIsDown, enabled);
				if (!string.IsNullOrEmpty(text))
				{
					Anchor textAnchor = leftAlignText ? Anchor.TextCentreLeft : Anchor.TextFirstLineCentre;
					Vector2 textPos = leftAlignText ? ss.centre + Vector2.right * (-ss.size.x / 2 + textOffsetX * scale) : ss.centre + Vector2.right * (textOffsetX * scale);
					Draw.Text(theme.font, Translate(text), fontSize_ss, textPos, textAnchor, textCol);
				}

				if (hasKeyboardFocus) DrawKeyboardFocus(centre, size);
			}

			// Update layout and return
			OnFinishedDrawingUIElement(centre, size);
			return buttonPressedThisFrame;
		}

		// ---- Keyboard navigation ----
		// Tab and the up and down arrows move a focus over the buttons of the frame, in the order
		// they are drawn; Enter presses the one that has it. A mouse press takes the focus away.

		static bool keyboardNavigation;
		static int focusedButton = -1;
		static int buttonsThisFrame;

		public static bool HasKeyboardFocus => focusedButton >= 0;

		// Call once a frame before drawing. Arrow keys are left alone where they mean something else.
		public static void UpdateKeyboardNavigation(bool allowed, bool arrows)
		{
			int count = buttonsThisFrame;
			buttonsThisFrame = 0;
			keyboardNavigation = allowed;
			if (!allowed || count == 0 || InputHelper.IsMouseDownThisFrame(MouseButton.Left))
			{
				focusedButton = -1;
				return;
			}

			int step = 0;
			if (InputHelper.IsKeyDownThisFrame(KeyCode.Tab)) step = InputHelper.ShiftIsHeld ? -1 : 1;
			else if (arrows && InputHelper.IsKeyDownThisFrame(KeyCode.DownArrow)) step = 1;
			else if (arrows && InputHelper.IsKeyDownThisFrame(KeyCode.UpArrow)) step = -1;
			if (step == 0)
			{
				if (focusedButton >= count) focusedButton = count - 1;
				return;
			}

			focusedButton = focusedButton < 0 ? (step > 0 ? 0 : count - 1) : (focusedButton + step + count) % count;
		}

		// Counts a button that can be pressed; true if it has the focus.
		static bool TakeKeyboardFocus(Vector2 centre_ss)
		{
			if (!keyboardNavigation || !Draw.IsPointInsideActiveMask(centre_ss)) return false;
			return buttonsThisFrame++ == focusedButton;
		}

		static bool KeyboardPressed() => InputHelper.IsKeyDownThisFrame(KeyCode.Return) || InputHelper.IsKeyDownThisFrame(KeyCode.KeypadEnter);

		static void DrawKeyboardFocus(Vector2 centre, Vector2 size)
		{
			Color col = new(1f, 0.79f, 0.28f);
			Vector2 half = size / 2 + Vector2.one * 0.12f;
			const float width = 0.16f;
			Vector2 a = centre - half, b = centre + half;
			DrawLine(a, new Vector2(a.x, b.y), width, col);
			DrawLine(new Vector2(a.x, b.y), b, width, col);
			DrawLine(b, new Vector2(b.x, a.y), width, col);
			DrawLine(new Vector2(b.x, a.y), a, width, col);
		}

		public static bool MouseInsideBounds(Bounds2D uiBounds)
		{
			(Vector2 centre, Vector2 size) ss = UIToScreenSpace(uiBounds.Centre, uiBounds.Size);
			return PointerInTouchableBounds(ss.centre, ss.size);
		}

		static bool PointerInTouchableBounds(Vector2 centre, Vector2 size, bool expandTouchTarget = true)
		{
			Vector2 hitSize = expandTouchTarget ? MobileInputBridge.ExpandTouchHitSize(size) : size;
			return InputHelper.MouseInBounds_ScreenSpace(centre, hitSize);
		}

		// Returns the index of the pressed button (-1 if none)
		public static int VerticalButtonGroup(string[] names, ButtonTheme theme, Vector2 pos, Vector2 buttonSize, bool fitToTextX, bool fitToTextY, float spacing) => VerticalButtonGroup(names, null, theme, pos, buttonSize, fitToTextX, fitToTextY, spacing);

		// Returns the index of the pressed button (-1 if none)
		public static int VerticalButtonGroup(string[] names, bool[] activeStates, ButtonTheme theme, Vector2 pos, Vector2 buttonSize, bool fitToTextX, bool fitToTextY, float spacing)
		{
			int buttonPressIndex = -1;
			for (int i = 0; i < names.Length; i++)
			{
				bool active = activeStates == null ? true : activeStates[i];
				if (Button(names[i], theme, pos, buttonSize, active, fitToTextX, fitToTextY))
				{
					buttonPressIndex = i;
				}

				pos.y -= PrevBounds.Height + spacing;
			}

			return buttonPressIndex;
		}

		// Returns the index of the pressed button (-1 if none)
		public static int HorizontalButtonGroup(string[] names, ButtonTheme theme, Vector2 pos, float regionWidth, float spacing, float pad, Anchor anchor) => HorizontalButtonGroup(names, null, theme, pos, regionWidth, spacing, pad, anchor);

		public static int HorizontalButtonGroup(ReadOnlySpan<string> names, ReadOnlySpan<bool> activeStates, ButtonTheme theme, Vector2 pos, float regionWidth, float spacing, float pad, Anchor anchor, bool ignoreInputs = false) => HorizontalButtonGroup(names, activeStates, theme, pos, Vector2.right * regionWidth, spacing, pad, anchor, true, ignoreInputs);

		public static int HorizontalButtonGroup(ReadOnlySpan<string> names, ReadOnlySpan<bool> activeStates, ButtonTheme theme, Vector2 pos, Vector2 size, float spacing, float pad, Anchor anchor, bool autoHeight = false, bool ignoreInputs = false)
		{
			int buttonPressIndex = -1;
			pos += Vector2.right * pad;
			size.x -= pad * 2;
			Vector2 centre = CalculateCentre(pos, size, anchor);

			Bounds2D bounds = Bounds2D.CreateEmpty();

			Anchor buttonAnchor = anchor switch
			{
				Anchor.TopLeft => Anchor.CentreTop,
				Anchor.BottomLeft => Anchor.CentreBottom,
				_ => Anchor.Centre
			};

			for (int i = 0; i < names.Length; i++)
			{
				(Vector2 buttonSize, Vector2 buttonCentre) = HorizontalLayout(names.Length, i, centre, size, spacing);
				Vector2 buttonPos = new(buttonCentre.x, pos.y);

				bool active = activeStates == null || activeStates[i];
				if (Button(names[i], theme, buttonPos, buttonSize, active, false, autoHeight, buttonAnchor, ignoreInputs: ignoreInputs))
				{
					buttonPressIndex = i;
				}

				bounds = Bounds2D.Grow(bounds, PrevBounds);
			}

			OnFinishedDrawingUIElement(bounds.Centre, bounds.Size);
			return buttonPressIndex;
		}

		// A stateful version of Button, allowing for more complex behaviour like detecting if button was pressed and then later released
		public static ButtonState Button_Stateful(UIHandle id, string text, ButtonTheme theme, Vector2 pos, Vector2 size, bool enabled, bool fitTextX, bool fitTextY, Anchor anchor)
		{
			ButtonState state = GetButtonState(id);
			// --- Calculate centre and size in screen space ---
			// Optionally resize button to fit text (given size is treated as padding in this case; text assumed single line)
			if (fitTextX || fitTextY)
			{
				float minSizeX = CalculateTextSize(text, theme.fontSize, theme.font).x;
				float minSizeY = Draw.CalculateTextBoundsSize(MString.AsSpan(), theme.fontSize, theme.font).y;
				float padX = minSizeY * theme.paddingScale.x;
				float padY = minSizeY * theme.paddingScale.y;
				if (fitTextX) size.x += minSizeX + padX;
				if (fitTextY) size.y += minSizeY + padY;
			}

			Vector2 centre = CalculateCentre(pos, size, anchor);
			(Vector2 centre, Vector2 size) ss = UIToScreenSpace(centre, size);

			if (IsRendering)
			{
				float fontSize_ss = theme.fontSize * scale;

				// --- Handle interation ---
				bool mouseInsideMask = Draw.IsPointInsideActiveMask(InputHelper.MousePos);
				bool mouseOver = mouseInsideMask && PointerInTouchableBounds(ss.centre, ss.size);
				bool mouseIsDown = InputHelper.IsMouseHeld(MouseButton.Left);
				if (InputHelper.IsMouseDownThisFrame(MouseButton.Left))
				{
					if (mouseOver) state.NotifyPressed();
					else state.NotifyCancelled();
				}

				if (InputHelper.IsMouseUpThisFrame(MouseButton.Left))
				{
					if (mouseOver && state.isDown) state.NotifyReleased();
					else state.NotifyCancelled();
				}

				// --- Draw ---
				Color buttonCol = theme.buttonCols.GetCol(mouseOver && MobileInputBridge.PointerHovering, mouseIsDown, enabled);
				Draw.RoundedQuad(ss.centre, ss.size, CornerRadius * scale, buttonCol);

				Color textCol = theme.textCols.GetCol(mouseOver && MobileInputBridge.PointerHovering, mouseIsDown, enabled);
				if (!string.IsNullOrEmpty(text))
				{
					Draw.Text(theme.font, text, fontSize_ss, ss.centre, Anchor.Centre, textCol);
				}
			}

			// Update layout and return
			OnFinishedDrawingUIElement(centre, size);
			return state;
		}

		public static void DrawToggle(UIHandle id, Vector2 pos, float size, CheckboxTheme theme, Anchor anchor = Anchor.Centre)
		{
			Vector2 boxSize = Vector2.one * size;
			Vector2 centre = CalculateCentre(pos, boxSize, anchor);

			if (IsRendering)
			{
				bool state = GetOrCreateState(id, checkBoxStates);
				(Vector2 centre, Vector2 size) ss = UIToScreenSpace(centre, boxSize);

				if (PointerInTouchableBounds(ss.centre, ss.size))
				{
					if (InputHelper.IsMouseDownThisFrame(MouseButton.Left))
					{
						state = !state;
						checkBoxStates[id] = state;
					}
				}

				DrawPanel(centre, boxSize, Color.red);
				DrawPanel(centre, Vector2.one * boxSize, Color.white);

				if (!state)
				{
					float thickness = ss.size.y / 15;
					float crossScale = ss.size.y * 0.3f;
					Draw.Line(ss.centre - Vector2.one * crossScale, ss.centre + Vector2.one * crossScale, thickness, theme.tickCol);
					Draw.Line(ss.centre + new Vector2(1, -1) * crossScale, ss.centre + new Vector2(-1, 1) * crossScale, thickness, theme.tickCol);
				}
			}

			OnFinishedDrawingUIElement(centre, boxSize);
		}

		public static int WheelSelector(UIHandle id, Span<string> elements, Vector2 pos, Vector2 size, WheelSelectorTheme theme, Anchor anchor = Anchor.Centre, bool allowWrapAround = true, bool enabled = true)
		{
			WheelSelectorState state = GetOrCreateState(id, wheelSelectorStates);
			state.index = WheelSelector(state.index, elements, pos, size, theme, anchor, allowWrapAround, enabled);
			return state.index;
		}

		// Lets one of several values be chosen; returns the index of the chosen one. Off and on are
		// a switch; a few values that fit stand side by side, all in view; a longer list shows one
		// at a time with arrows either side of it.
		public static int WheelSelector(int elementIndex, Span<string> elements, Vector2 pos, Vector2 size, WheelSelectorTheme theme, Anchor anchor = Anchor.Centre, bool allowWrapAround = true, bool enabled = true)
		{
			Vector2 centre = CalculateCentre(pos, size, anchor);

			if (IsRendering)
			{
				if (IsOffOn(elements)) elementIndex = DrawSwitch(elementIndex, centre, size, theme, enabled);
				else if (FitsSideBySide(elements, size, theme, out float fontSize)) elementIndex = DrawSideBySide(elementIndex, elements, centre, size, theme, fontSize, enabled);
				else elementIndex = DrawWheel(elementIndex, elements, centre, size, theme, allowWrapAround, enabled);
			}

			OnFinishedDrawingUIElement(centre, size);
			return elementIndex;
		}

		static bool IsOffOn(Span<string> elements) =>
			elements.Length == 2 &&
			string.Equals(elements[0], "OFF", StringComparison.OrdinalIgnoreCase) &&
			string.Equals(elements[1], "ON", StringComparison.OrdinalIgnoreCase);

		// A switch at the right end of the area; the whole area can be clicked.
		static int DrawSwitch(int elementIndex, Vector2 centre, Vector2 size, WheelSelectorTheme theme, bool enabled)
		{
			ButtonTheme hidden = theme.buttonTheme;
			hidden.buttonCols = new ButtonTheme.StateCols(Color.clear, Color.clear, Color.clear, Color.clear);
			if (Button(string.Empty, hidden, centre, size, enabled, false, false)) elementIndex = 1 - elementIndex;

			bool on = elementIndex == 1;
			float height = Mathf.Min(size.y * 0.72f, 2f);
			Vector2 trackSize = new(height * 1.9f, height);
			Vector2 trackCentre = new(centre.x + size.x / 2 - trackSize.x / 2 - 0.2f, centre.y);
			Color trackCol = !enabled ? theme.buttonTheme.buttonCols.inactive : on ? theme.buttonTheme.buttonCols.hover : theme.buttonTheme.buttonCols.normal;
			Color knobCol = enabled ? theme.textCol : theme.inactiveTextCol;
			DrawRoundedPanel(trackCentre, trackSize, trackCol, Anchor.Centre, height / 2);
			float knobShift = (trackSize.x - height) / 2 * (on ? 1 : -1);
			DrawCircle(trackCentre + Vector2.right * knobShift, height * 0.36f, knobCol);
			return elementIndex;
		}

		static bool FitsSideBySide(Span<string> elements, Vector2 size, WheelSelectorTheme theme, out float fontSize)
		{
			fontSize = theme.buttonTheme.fontSize;
			if (elements.Length is < 2 or > 4) return false;

			float widest = 0;
			foreach (string element in elements) widest = Mathf.Max(widest, CalculateTextSize(element, fontSize, theme.buttonTheme.font).x);
			float room = size.x / elements.Length - 0.9f;
			if (widest > room) fontSize *= room / widest;
			const float smallestReadable = 0.8f;
			return fontSize >= smallestReadable;
		}

		static int DrawSideBySide(int elementIndex, Span<string> elements, Vector2 centre, Vector2 size, WheelSelectorTheme theme, float fontSize, bool enabled)
		{
			DrawRoundedPanel(centre, size, theme.backgroundCol);
			const float inset = 0.15f;
			Vector2 partSize = new((size.x - inset * 2) / elements.Length, size.y - inset * 2);
			float left = centre.x - size.x / 2 + inset;

			for (int i = 0; i < elements.Length; i++)
			{
				ButtonTheme part = theme.buttonTheme;
				part.fontSize = fontSize;
				ButtonTheme.StateCols cols = part.buttonCols;
				part.buttonCols = i == elementIndex
					? new ButtonTheme.StateCols(cols.hover, cols.hover, cols.pressed, cols.inactive)
					: new ButtonTheme.StateCols(theme.backgroundCol, cols.normal, cols.pressed, theme.backgroundCol);
				if (Button(elements[i], part, new Vector2(left + partSize.x * (i + 0.5f), centre.y), partSize, enabled, false, false)) elementIndex = i;
			}

			return elementIndex;
		}

		static int DrawWheel(int elementIndex, Span<string> elements, Vector2 centre, Vector2 size, WheelSelectorTheme theme, bool allowWrapAround, bool enabled)
		{
			float buttonWidth = theme.buttonTheme.fontSize * 1.5f;
			Vector2 buttonSize = new(buttonWidth, size.y);
			Vector2 textSize = new(size.x - buttonWidth * 2, size.y);
			DrawRoundedPanel(centre, size, theme.backgroundCol);

			using (CreateMaskScope(Bounds2D.CreateFromCentreAndSize(centre, textSize)))
			{
				DrawText(elements[elementIndex], theme.buttonTheme.font, theme.buttonTheme.fontSize, centre, Anchor.TextFirstLineCentre, enabled ? theme.textCol : theme.inactiveTextCol);
			}

			bool enabledLeft = (elementIndex > 0 || allowWrapAround) && enabled;
			bool enabledRight = (elementIndex < elements.Length - 1 || allowWrapAround) && enabled;
			int delta = 0;
			if (Button("<", theme.buttonTheme, centre - new Vector2(size.x / 2, 0), buttonSize, enabledLeft, false, false, Anchor.CentreLeft)) delta--;
			if (Button(">", theme.buttonTheme, centre + new Vector2(size.x / 2, 0), buttonSize, enabledRight, false, false, Anchor.CentreRight)) delta++;
			return (elementIndex + delta + elements.Length) % elements.Length;
		}

		public static void DrawCanvasRegion(Color col)
		{
			Draw.Quad(CalculateCentre(canvasBottomLeft, canvasSize, Anchor.BottomLeft), canvasSize, col);
		}

		public static void DrawLetterboxes()
		{
			Vector2 canvasTopRight = canvasBottomLeft + canvasSize;
			Color col = Color.black;
			// ---- Left/right letterbox ----
			if (canvasBottomLeft.x > 0)
			{
				Vector2 size = new(canvasBottomLeft.x, screenSize.y);
				Draw.Quad(CalculateCentre(Vector2.zero, size, Anchor.BottomLeft), size, col);
			}

			if (canvasTopRight.x < screenSize.x)
			{
				Vector2 size = new(screenSize.x - canvasTopRight.x, screenSize.y);
				Draw.Quad(CalculateCentre(Vector2.right * canvasTopRight.x, size, Anchor.BottomLeft), size, col);
			}

			// ---- Top/bottom letterbox ----
			if (canvasBottomLeft.y > 0)
			{
				Vector2 size = new(screenSize.x, canvasBottomLeft.y);
				Draw.Quad(CalculateCentre(Vector2.zero, size, Anchor.BottomLeft), size, col);
			}

			if (canvasTopRight.y < screenSize.y)
			{
				Vector2 size = new(screenSize.x, screenSize.y - canvasTopRight.y);
				Draw.Quad(CalculateCentre(Vector2.up * canvasTopRight.y, size, Anchor.BottomLeft), size, col);
			}
		}

		//  --------------------------- Helper functions ---------------------------

		public static Vector2 ScreenToUISpace(Vector2 point) => (point - canvasBottomLeft) / scale;

		public static Bounds2D UIToScreenSpace(Bounds2D bounds) => new(UIToScreenSpace(bounds.Min), UIToScreenSpace(bounds.Max));

		public static Vector2 UIToScreenSpace(Vector2 point) => canvasBottomLeft + point * scale;

		static (Vector2 centre, Vector2 size) UIToScreenSpace(Vector2 centre, Vector2 size) => (canvasBottomLeft + centre * scale, size * scale);

		public static float CalculateSizeToFitElements(float boundsSize, float spacing, int numElements)
		{
			if (numElements <= 0) return 0;
			return (boundsSize - spacing * (numElements - 1)) / numElements;
		}

		public static string CreateColouredText(string text, Color color)
		{
			return $"<color=#{ColorUtility.ToHtmlStringRGBA(color)}>{text}</color>";
		}

		// TODO: Handle rich text tags
		// The text is translated first, so that it is broken into lines in the language shown.
		public static string LineBreakByCharCount(string text, int maxCharsPerLine) => LineBreakByCharCount(Translate(text ?? string.Empty).AsSpan(), maxCharsPerLine);

		public static string LineBreakByCharCount(ReadOnlySpan<char> text, int maxCharsPerLine)
		{
			maxCharsPerLine = Mathf.Max(1, maxCharsPerLine);
			StringBuilder sb = new();
			int textLenPrev = text.Length;

			while (text.Length > 0)
			{
				string line = GetNextLine(ref text, maxCharsPerLine).ToString();
				sb.Append(line).Append('\n'); // not AppendLine: "\r\n" on Windows would show up and stop the lines being translated

				if (text.Length == textLenPrev)
				{
					throw new Exception("Failed to make progress");
				}

				textLenPrev = text.Length;
			}

			return sb.ToString();
		}


		static ReadOnlySpan<char> GetNextLine(ref ReadOnlySpan<char> text, int maxLineLength)
		{
			string word = string.Empty;
			string line = string.Empty;

			for (int i = 0; i < text.Length; i++)
			{
				char c = text[i];

				// End of word
				if (c is ' ' or '\n' || i == text.Length - 1)
				{
					if (c != ' ' && c != '\n') word += c; // add the final char

					if (word.Length > 0)
					{
						if (line.Length + word.Length <= maxLineLength)
						{
							line += word;
							word = string.Empty;
						}
						else
						{
							if (word.Length > maxLineLength) // word too long to fit on a line even by itself, so have to split it up
							{
								line += word;
								line = line.AsSpan(0, maxLineLength).ToString();
							}

							break;
						}
					}

					if (c == ' ') line += c; // add the space
					if (c == '\n')
					{
						line += ' '; // treat newline char as space (so it gets cut off from next line)
						break;
					}
				}
				else
				{
					if (line.Length >= maxLineLength) break; // non-space character, and length limit is reached, so exit
					word += c;
				}
			}

			text = text.Length > line.Length ? text.Slice(line.Length) : string.Empty.AsSpan();
			return line.AsSpan(0, Mathf.Min(line.Length, maxLineLength)); // cut off any trailing spaces that exceeded the length limit
		}

		static T GetOrCreateState<T>(UIHandle id, Dictionary<UIHandle, T> statesLookup) where T : new()
		{
			if (!statesLookup.TryGetValue(id, out T state))
			{
				state = new T();
				statesLookup.Add(id, state);
			}

			return state;
		}

		public static ColourPickerState GetColourPickerState(UIHandle id) => GetOrCreateState(id, colPickerStates);

		public static InputFieldState GetInputFieldState(UIHandle id) => GetOrCreateState(id, inputFieldStates);

		public static ButtonState GetButtonState(UIHandle id) => GetOrCreateState(id, buttonStates);

		public static ScrollBarState GetScrollbarState(UIHandle id) => GetOrCreateState(id, scrollbarStates);

		public static WheelSelectorState GetWheelSelectorState(UIHandle id) => GetOrCreateState(id, wheelSelectorStates);

		public static void ResetAllStates()
		{
			inputFieldStates.Clear();
			colPickerStates.Clear();
			buttonStates.Clear();
			scrollbarStates.Clear();
			wheelSelectorStates.Clear();
		}

		public static void OverridePreviousBounds(Bounds2D bounds)
		{
			OnFinishedDrawingUIElement(bounds);
		}

		// Update bounds, etc. once element has been drawn. Given centre/size must be in UI space (not screen-space!)
		static void OnFinishedDrawingUIElement(Vector2 centre, Vector2 size)
		{
			OnFinishedDrawingUIElement(Bounds2D.CreateFromCentreAndSize(centre, size));
		}

		// Update bounds, etc. once element has been drawn. Given bounds must be in UI space (not screen-space!)
		static void OnFinishedDrawingUIElement(Bounds2D bounds)
		{
			PrevBounds = bounds;

			if (boundsScopes.TryGetCurrentScope(out BoundsScope activeBoundsScope))
			{
				activeBoundsScope.Grow(bounds.Min, bounds.Max);
			}

			if (IsRendering && mouseOverUIFrameIndex != Time.frameCount)
			{
				if (MouseInsideBounds(bounds)) mouseOverUIFrameIndex = Time.frameCount;
			}
		}

		static float Remap01(float min, float max, float val)
		{
			if (max - min == 0) return 0.5f;
			if (val <= min) return 0;
			if (val >= max) return 1;
			return (val - min) / (max - min);
		}


		public class UIScope : IDisposable
		{
			public float width = DefaultWidth;
			public float aspect;
			public Vector2 canvasBottomLeft;
			public Vector2 canvasSize;
			public bool drawLetterboxes;
			public float invScale;
			public float scale;
			public Vector2 screenSize;

			public void Dispose()
			{
				if (drawLetterboxes) DrawLetterboxes();
				uiScopes.ExitScope();
			}
		}

		public class BoundsScope : IDisposable
		{
			public bool DrawUI; //
			public bool IsEmpty;
			public Vector2 Max;
			public Vector2 Min;

			public void Dispose()
			{
				boundsScopes.ExitScope();

				// Grow the parent bounds
				if (boundsScopes.TryGetCurrentScope(out BoundsScope parent))
				{
					parent.Grow(Min, Max);
				}
			}

			public Bounds2D GetBounds() => IsEmpty ? new Bounds2D(Vector2.zero, Vector2.zero) : new Bounds2D(Min, Max);

			public void Init(bool draw)
			{
				Min = Vector2.one * float.MaxValue;
				Max = Vector2.one * float.MinValue;
				IsEmpty = true;
				DrawUI = draw;
			}

			public void Grow(Vector2 min, Vector2 max)
			{
				Min = Vector2.Min(min, Min);
				Max = Vector2.Max(max, Max);
				IsEmpty = false;
			}
		}

		public class DisabledScope : IDisposable
		{
			public bool IsDisabled;
			Scope<DisabledScope> scope;


			public void Dispose()
			{
				scope.ExitScope();
			}


			public void Init(bool disabled, Scope<DisabledScope> scope)
			{
				IsDisabled = disabled;
				this.scope = scope;
			}
		}
	}
}
