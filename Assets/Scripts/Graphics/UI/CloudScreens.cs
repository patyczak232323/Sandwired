using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using DLS.Description;
using DLS.Game;
using DLS.SaveSystem;
using Seb.Helpers;
using Seb.Helpers.InputHandling;
using Seb.Types;
using Seb.Vis;
using Seb.Vis.UI;
using UnityEngine;

namespace DLS.Graphics
{
	// The gallery, the account and sharing a project. The desktop and the phone menu both show
	// these screens, each in its own frame: everything is laid out in the area it is given.
	public static class CloudScreens
	{
		enum Page
		{
			Gallery,
			Item,
			Report,
			Account,
			RecoveryCode,
			ChangePassword,
			DeleteAccount,
			Share
		}

		static Page page = Page.Gallery;
		static readonly Stack<Page> before = new();

		static bool touch;
		static Rect area; // what is left of the screen for the page

		// ---- For the menus ----

		public static bool InGallery => Root is Page.Gallery;
		public static bool InAccount => Root is Page.Account;
		static Page Root => before.Count > 0 ? before.Last() : page;
		public static bool CanGoBack => before.Count > 0;

		public static string Title => page switch
		{
			Page.Gallery => "GALLERY",
			Page.Item or Page.Report => "SHARED PROJECT",
			Page.Share => "SHARE",
			_ => "CLOUD"
		};

		public static string Subtitle => page switch
		{
			Page.Gallery => "Projects people made. Open a copy, look inside, change it.",
			Page.Item or Page.Report => "Opening it saves a copy among your projects.",
			Page.Share => "Send a link to someone, or show the project to everyone in the gallery.",
			_ => "Your projects on every computer you use."
		};

		public static void OpenGallery()
		{
			Go(Page.Gallery, true);
			if (tab == Tab.Mine && !Cloud.Account.SignedIn) tab = Tab.Newest;
			LoadGallery();
		}

		public static void OpenAccount()
		{
			Go(Page.Account, true);
			RefreshAccount();
		}

		public static void OpenShare(string projectName)
		{
			Go(Page.Share, true);
			if (shareProject != projectName) StartSharing(projectName);
			// The link leads to the project as it was then: once it is changed, a new one is needed.
			else if (shareCode != null && CloudSync.Stamp(projectName) != shareStamp) shareCode = null;
			Cloud.ForgetFilePictures();
			pictureFiles = Cloud.PictureFiles(projectName);
			chosenPictures.RemoveAll(file => !pictureFiles.Contains(file));
		}

		// Back from taking a picture, which is now one of those to publish.
		public static void ReturnFromPictures(string projectName, IEnumerable<string> taken)
		{
			OpenShare(projectName);
			foreach (string file in taken)
			{
				if (pictureFiles.Contains(file) && !chosenPictures.Contains(file) && chosenPictures.Count < Cloud.MaxPictures) chosenPictures.Add(file);
			}
		}

		public static void OpenCode(string code)
		{
			Go(Page.Gallery, true);
			LoadGallery();
			FindCode(code);
		}

		// Returns false if there was nowhere to go back to.
		public static bool GoBack()
		{
			if (before.Count == 0) return false;
			MobileInputBridge.DismissKeyboard();
			page = before.Pop();
			Arrived();
			if (page == Page.Account) RefreshAccount();
			return true;
		}

		static void Go(Page next, bool asRoot = false)
		{
			MobileInputBridge.DismissKeyboard();
			if (asRoot) before.Clear();
			else before.Push(page);
			page = next;
			Arrived();
		}

		static void Arrived()
		{
			notice = null;
			confirming = null;
			ForgetPasswords();
			if (page != Page.Gallery) UI.GetScrollbarState(ID_PageScroll).scrollY = 0;
		}

		public static void Reset()
		{
			page = Page.Gallery;
			before.Clear();
			items.Clear();
			item = null;
			busy = null;
			shareProject = null;
			cloudProjects = null;
			ForgetSecrets();
		}

		// ---- Drawing ----

		static readonly UIHandle ID_PageScroll = new("Cloud_PageScroll");
		static readonly UIHandle ID_GalleryScroll = new("Cloud_GalleryScroll");
		static readonly UI.ScrollViewDrawContentFunc drawPage = DrawPage;
		static readonly UI.ScrollViewDrawContentFunc drawGrid = DrawGrid;

		static string notice; // a line at the bottom: what went wrong, or that it went well
		static bool noticeIsError;
		static string busy; // what the player is waiting for

		// A phone's keyboard just covered the lower part of the page.
		static bool keyboardAppeared;
		static float lastBottom;

		// True while the arrows and Enter belong to the text being written.
		public static bool IsWriting => page == Page.Share && UI.GetInputFieldState(ID_About).focused;

		public static void Draw(Rect where, bool forTouch)
		{
			touch = forTouch;
			area = where;
			keyboardAppeared = touch && MobileInputBridge.KeyboardVisible && where.yMin > lastBottom + 1;
			lastBottom = where.yMin;

			// The code is shown only once, so not before the player says it is written down does
			// anything else take its place: not the way back, nor another page opened meanwhile.
			if (recoveryCode != null && page != Page.RecoveryCode) Go(Page.RecoveryCode);

			string line = busy ?? notice;
			if (!string.IsNullOrEmpty(line))
			{
				float height = touch ? 3f : 2.4f;
				UI.DrawRoundedPanel(new Vector2(area.xMin, area.yMin), new Vector2(area.width, height), MobileTheme.CardCol, Anchor.BottomLeft);
				Color col = busy != null ? SandwiredUI.SecondaryText : noticeIsError ? SandwiredUI.Gold : SandwiredUI.RunningText;
				Say(MobileTheme.Fit(line, area.width - 2, 0.56f * Zoom), new Vector2(area.xMin + 1, area.yMin + height / 2), 0.56f, col);
				area.yMin += height + 0.6f;
			}

			if (page == Page.Gallery)
			{
				DrawGallery();
				return;
			}

			UI.DrawScrollView(ID_PageScroll, new Vector2(area.xMin, area.yMax), new Vector2(area.width + ScrollBarRoom, area.height), Anchor.TopLeft, MainMenu.CardScrollTheme, drawPage);
		}

		// The scroll bar is beside the content.
		static float ScrollBarRoom => touch ? 1f : 1.6f;

		static void DrawPage(Vector2 topLeft, float width, bool isLayoutPass)
		{
			left = topLeft.x;
			y = topLeft.y;
			pageWidth = area.width;
			layoutPass = isLayoutPass;
			switch (page)
			{
				case Page.Item: DrawItem(); break;
				case Page.Report: DrawReport(); break;
				case Page.Account: DrawAccount(); break;
				case Page.RecoveryCode: DrawRecoveryCode(); break;
				case Page.ChangePassword: DrawChangePassword(); break;
				case Page.DeleteAccount: DrawDeleteAccount(); break;
				case Page.Share: DrawShare(); break;
			}

			Occupy(new Vector2(left, y), new Vector2(pageWidth, touch ? 3 : 1));
		}

		static void Fail(string error)
		{
			notice = error;
			noticeIsError = true;
		}

		static void Succeed(string text)
		{
			notice = text;
			noticeIsError = false;
		}

		// Ends what the player was waiting for. True if it went well.
		static bool Finished(string error)
		{
			busy = null;
			if (error != null) Fail(error);
			else notice = null;
			return error == null;
		}

		// ---- Laying out a page: from the top down, in a column ----

		static float left;
		static float y;
		static float pageWidth;
		static bool layoutPass;

		static float Zoom => touch ? 1.5f : DesktopTheme.TextZoom;
		static float ButtonHeight => touch ? 4.4f : 2.7f;
		static float ColumnWidth => Mathf.Min(pageWidth, touch ? 64 : 52);

		static ButtonTheme Neutral => touch ? MobileTheme.Neutral : DesktopTheme.Neutral;
		static ButtonTheme Primary => touch ? MobileTheme.Primary : DesktopTheme.Primary;
		static ButtonTheme Danger => touch ? MobileTheme.Danger : DesktopTheme.Danger;
		static ButtonTheme Quiet => touch ? MobileTheme.Quiet : DesktopTheme.Quiet;
		static ButtonTheme Toggle(bool on) => on ? Primary : Neutral;

		static void Occupy(Vector2 topLeft, Vector2 size) => UI.OverridePreviousBounds(Bounds2D.CreateFromTopLeftAndSize(topLeft, size));

		static void Say(string text, Vector2 pos, float scale, Color col, Anchor anchor = Anchor.TextCentreLeft, bool bold = false) => MobileTheme.Text(text, pos, scale * Zoom, col, anchor, bold);

		// Words that people wrote: shown as they are, never translated.
		static void Quote(string text, Vector2 pos, float scale, Color col, Anchor anchor = Anchor.TextCentreLeft, bool bold = false)
		{
			DrawSettings.UIThemeDLS theme = DrawSettings.ActiveUITheme;
			UI.DrawTextAsIs(text, bold ? theme.FontBold : theme.FontRegular, theme.FontSizeRegular * scale * Zoom, pos, anchor, col);
		}

		static float QuoteWidth(ReadOnlySpan<char> text, float scale, bool bold = false)
		{
			DrawSettings.UIThemeDLS theme = DrawSettings.ActiveUITheme;
			return UI.CalculateTextSize(text, theme.FontSizeRegular * scale * Zoom, bold ? theme.FontBold : theme.FontRegular).x;
		}

		static readonly Dictionary<(string, float, float, bool), List<string>> wrapped = new();

		// Splits what someone wrote into lines that fit, also inside a word too long for one.
		static List<string> WrapQuote(string text, float width, float scale, bool bold = false, int maxLines = int.MaxValue)
		{
			(string, float, float, bool) key = (text, width, scale * Zoom, bold);
			if (!wrapped.TryGetValue(key, out List<string> lines))
			{
				if (wrapped.Count > 200) wrapped.Clear();
				wrapped[key] = lines = new List<string>();
				foreach (string paragraph in text.Split('\n'))
				{
					int start = 0;
					while (true)
					{
						int fits = start;
						int space = -1;
						while (fits < paragraph.Length && QuoteWidth(paragraph.AsSpan(start, fits + 1 - start), scale, bold) <= width)
						{
							if (paragraph[fits] == ' ') space = fits;
							fits++;
						}

						if (fits >= paragraph.Length) break;
						int end = space > start ? space : Mathf.Max(fits, start + 1);
						lines.Add(paragraph.Substring(start, end - start));
						start = space > start ? space + 1 : end;
					}

					lines.Add(paragraph.Substring(start));
				}
			}

			if (lines.Count <= maxLines) return lines;
			List<string> cut = lines.GetRange(0, maxLines);
			cut[^1] = cut[^1].TrimEnd() + "...";
			return cut;
		}

		static void Paragraph(string text, float scale, Color col, float width) => Lines(MobileTheme.Wrap(text, width, scale * Zoom), scale, col, false);
		static void QuoteParagraph(string text, float scale, Color col, float width, bool bold = false) => Lines(WrapQuote(text, width, scale, bold), scale, col, bold);

		static void Lines(List<string> lines, float scale, Color col, bool bold)
		{
			float height = 2.35f * scale * Zoom;
			foreach (string line in lines)
			{
				if (line.Length > 0) Quote(line, new Vector2(left, y - height / 2), scale, col, Anchor.TextCentreLeft, bold);
				y -= height;
			}
		}

		static void Heading(string text)
		{
			Say(text, new Vector2(left, y - 1.1f), 0.5f, SandwiredUI.Gold, Anchor.TextCentreLeft, true);
			y -= 2.5f;
		}

		static bool Press(string label, ButtonTheme theme, float x, float width, bool enabled = true) => PressAt(label, theme, new Vector2(x, y), new Vector2(width, ButtonHeight), enabled);

		static bool PressAt(string label, ButtonTheme theme, Vector2 topLeft, Vector2 size, bool enabled = true) =>
			UI.Button(label, theme, topLeft, size, enabled, false, false, Anchor.TopLeft, false, 0, false, false) && !layoutPass;

		// A button that wants to be pressed twice.
		static string confirming;

		static bool PressTwice(string label, string sure, ButtonTheme theme, float x, float width, bool enabled = true)
		{
			bool asked = confirming == label;
			if (!Press(asked ? sure : label, asked ? Danger : theme, x, width, enabled)) return false;
			confirming = asked ? null : label;
			return asked;
		}

		static void NextRow(float gap = 0.7f) => y -= ButtonHeight + gap;

		static InputFieldTheme FieldTheme
		{
			get
			{
				InputFieldTheme theme = DrawSettings.ActiveUITheme.ChipNameInputField;
				theme.fontSize = DrawSettings.ActiveUITheme.FontSizeRegular * 0.66f * Zoom;
				theme.bgCol = MobileTheme.CardCol;
				theme.textCol = Color.white;
				theme.defaultTextCol = new Color(1, 1, 1, 0.45f);
				theme.focusBorderCol = SandwiredUI.Accent;
				return theme;
			}
		}

		static InputFieldState Field(UIHandle id, string hint, float width, int maxLength, UI.InputKind kind = UI.InputKind.Line, float height = 0, string label = null)
		{
			if (label != null)
			{
				Say(label, new Vector2(left, y - 0.8f), 0.5f, SandwiredUI.SecondaryText);
				y -= 1.9f;
			}

			if (height == 0) height = ButtonHeight;
			InputFieldState state = UI.InputField(id, FieldTheme, new Vector2(left, y), new Vector2(width, height), hint, Anchor.TopLeft, 0.8f, text => text.Length <= maxLength, false, kind);
			y -= height + 0.8f;
			if (keyboardAppeared && !layoutPass && state.focused && y < area.yMin) UI.GetScrollbarState(ID_PageScroll).scrollY += area.yMin - y;
			return state;
		}

		// ---- The gallery ----

		enum Tab
		{
			Newest,
			MostLiked,
			Mine
		}

		static readonly UIHandle ID_Search = new("Cloud_Search");
		static readonly UIHandle ID_Code = new("Cloud_Code");

		static Tab tab = Tab.Newest;
		static readonly List<Cloud.Item> items = new();
		static bool more;
		static int nextPage;
		static int galleryRequest; // the answer to an earlier one no longer matters
		static bool galleryLoading;
		static string galleryError;
		static string searched = string.Empty;
		static float searchChanged = -1;

		static void LoadGallery(bool nextPart = false)
		{
			if (!nextPart)
			{
				nextPage = 0;
				searchChanged = -1;
				searched = UI.GetInputFieldState(ID_Search).text.Trim();
				Cloud.RetryPictures();
			}

			int request = ++galleryRequest;
			galleryLoading = true;
			galleryError = null;
			if (tab == Tab.Mine) Cloud.MyItems(Loaded);
			else Cloud.Gallery(tab == Tab.MostLiked, searched, nextPage, Loaded);

			void Loaded(string error, List<Cloud.Item> found, bool anyMore)
			{
				if (request != galleryRequest) return;
				galleryLoading = false;
				galleryError = error;
				if (error != null) return;
				if (!nextPart)
				{
					items.Clear();
					UI.GetScrollbarState(ID_GalleryScroll).scrollY = 0;
				}

				// A project can move to the next part while the first one is being looked at.
				foreach (Cloud.Item i in found)
				{
					if (items.All(known => known.Code != i.Code)) items.Add(i);
				}

				more = anyMore;
				nextPage++;
			}
		}

		static void Show(Tab next)
		{
			if (tab == next) return;
			tab = next;
			items.Clear();
			more = false;
			LoadGallery();
		}

		static void FindCode(string code)
		{
			busy = "Looking for the project...";
			Cloud.Find(code, (error, found) =>
			{
				if (Finished(error)) OpenItem(found);
			});
		}

		static void DrawGallery()
		{
			layoutPass = false;
			left = area.xMin;
			y = area.yMax;
			bool narrow = area.width < 60;
			const float gap = 0.5f;

			// The tabs, the search and a code from a friend; on a narrow screen in two rows.
			float tabWidth = narrow ? (area.width - gap * 2) / 3 : 10.5f;
			if (Press("NEWEST", Toggle(tab == Tab.Newest), left, tabWidth)) Show(Tab.Newest);
			if (Press("MOST LIKED", Toggle(tab == Tab.MostLiked), left + tabWidth + gap, tabWidth)) Show(Tab.MostLiked);
			if (Press("MINE", Toggle(tab == Tab.Mine), left + (tabWidth + gap) * 2, tabWidth))
			{
				if (Cloud.Account.SignedIn) Show(Tab.Mine);
				else
				{
					Go(Page.Account);
					Fail("Sign in to see the projects you shared.");
				}
			}

			float x = left + (tabWidth + gap) * 3;
			if (narrow)
			{
				NextRow(gap);
				x = left;
			}

			float right = area.xMax;
			const float openWidth = 8;
			float fieldWidth = (right - x - openWidth - gap * 2) / 2;
			InputFieldState search = UI.InputField(ID_Search, FieldTheme, new Vector2(x, y), new Vector2(fieldWidth, ButtonHeight), "Search", Anchor.TopLeft, 0.8f, text => text.Length <= 60);
			InputFieldState code = UI.InputField(ID_Code, FieldTheme, new Vector2(x + fieldWidth + gap, y), new Vector2(fieldWidth, ButtonHeight), "Link or code", Anchor.TopLeft, 0.8f, text => text.Length <= 200);
			string wanted = ShareCode.Find(code.text);
			bool enter = code.focused && InputHelper.IsKeyDownThisFrame(KeyCode.Return);
			if ((Press("OPEN", Primary, right - openWidth, openWidth, wanted != null && busy == null) || enter && busy == null) && wanted != null)
			{
				code.ClearText();
				FindCode(wanted);
			}

			// The search starts once the player stops typing.
			if (tab != Tab.Mine && search.text.Trim() != searched)
			{
				if (searchChanged < 0 || search.lastInputTime > searchChanged) searchChanged = search.lastInputTime;
				if (Time.time - searchChanged > 0.5f) LoadGallery();
			}

			NextRow(1);
			UI.DrawScrollView(ID_GalleryScroll, new Vector2(left, y), new Vector2(area.width + ScrollBarRoom, y - area.yMin), Anchor.TopLeft, MainMenu.CardScrollTheme, drawGrid);
		}

		static void DrawGrid(Vector2 topLeft, float _, bool isLayoutPass)
		{
			layoutPass = isLayoutPass;
			float width = area.width;
			const float gap = 1;
			int columns = Mathf.Clamp(Mathf.RoundToInt(width / (touch ? 29 : 24)), 1, 4);
			float cardWidth = (width - gap * (columns - 1)) / columns;
			float cardHeight = cardWidth * 9 / 16 + 4.3f * Zoom / 1.2f;

			for (int i = 0; i < items.Count; i++)
			{
				Vector2 pos = topLeft + new Vector2(i % columns * (cardWidth + gap), -(i / columns) * (cardHeight + gap));
				if (DrawCard(items[i], pos, new Vector2(cardWidth, cardHeight))) OpenItem(items[i]);
			}

			left = topLeft.x;
			y = topLeft.y - (items.Count + columns - 1) / columns * (cardHeight + gap);
			if (galleryError != null)
			{
				Paragraph(galleryError, 0.6f, SandwiredUI.Gold, width);
				y -= 0.6f;
				if (Press("TRY AGAIN", Neutral, left, 14)) LoadGallery(nextPage > 0);
			}
			else if (galleryLoading) Paragraph("Loading...", 0.6f, SandwiredUI.DimText, width);
			else if (items.Count == 0) Paragraph(NothingHere(), 0.6f, SandwiredUI.DimText, width);
			else if (more && Press("SHOW MORE", Neutral, left, width)) LoadGallery(true);

			Occupy(new Vector2(left, y), new Vector2(width, ButtonHeight + 1));
		}

		static string NothingHere() => tab != Tab.Mine && searched.Length > 0 ? "Nothing matches this search."
			: (tab == Tab.Mine ? "You have not shared anything yet." : "The gallery is empty so far. Be the first!") + " " +
			  (touch ? "On the start screen, press MANAGE next to a project, then SHARE." : "In PROJECTS, press SHARE next to a project.");

		static bool DrawCard(Cloud.Item i, Vector2 topLeft, Vector2 size)
		{
			ButtonTheme theme = Quiet;
			theme.buttonCols = new ButtonTheme.StateCols(MobileTheme.PanelCol, MobileTheme.CardCol, MobileTheme.CardCol, MobileTheme.PanelCol);
			bool pressed = PressAt(string.Empty, theme, topLeft, size);
			float pictureHeight = size.x * 9 / 16;
			const float edge = 0.25f;
			DrawPicture(i, 0, true, topLeft + new Vector2(edge, -edge), new Vector2(size.x - edge * 2, pictureHeight - edge * 2), false);

			float textLeft = topLeft.x + 0.9f;
			float room = size.x - 1.8f;
			float line = (size.y - pictureHeight) / 2;
			string title = WrapQuote(i.Title, room, 0.62f, true, 1)[0];
			Quote(title, new Vector2(textLeft, topLeft.y - pictureHeight - line * 0.6f), 0.62f, Color.white, Anchor.TextCentreLeft, true);

			string state = StateOf(i);
			string about = tab == Tab.Mine && state != null ? Language.Translate(state) : ByAuthor(i) + "  •  " + Language.Translate(Likes(i));
			Quote(WrapQuote(about, room, 0.48f, false, 1)[0], new Vector2(textLeft, topLeft.y - pictureHeight - line * 1.4f), 0.48f, tab == Tab.Mine && i.State != "public" ? SandwiredUI.Gold : SandwiredUI.DimText);
			Occupy(topLeft, size);
			return pressed;
		}

		static string ByAuthor(Cloud.Item i) => (Language.IsPolish ? "autor: " : "by ") + i.Author;
		static string Likes(Cloud.Item i) => i.Likes == 1 ? "1 like" : i.Likes + " likes";

		static string StateOf(Cloud.Item i) => i.State switch
		{
			"public" => "In the gallery",
			"link" => "For people with the link",
			"pending" => "Waiting for approval",
			"rejected" => "Not accepted to the gallery",
			"hidden" => "Hidden after reports",
			_ => null
		};

		// whole: all of it, with bars at the sides if it has another shape; else it fills the area.
		static void DrawPicture(Cloud.Item i, int index, bool small, Vector2 topLeft, Vector2 size, bool whole)
		{
			UI.DrawPanel(topLeft, size, MobileTheme.BarCol, Anchor.TopLeft);
			Vector2 centre = topLeft + new Vector2(size.x, -size.y) / 2;
			Texture picture = layoutPass ? null : Cloud.PictureOf(i, index, small);
			if (picture == null && !small && !layoutPass) picture = Cloud.PictureOf(i, index, true); // until the large one is here
			if (picture == null)
			{
				if (i.Pictures.Length == 0) SandwiredLogo.Draw(centre, size.y * 0.6f);
				return;
			}

			if (whole)
			{
				(string _, int width, int height) = i.Pictures[index];
				float scale = Mathf.Min(size.x / width, size.y / height);
				size = new Vector2(width, height) * scale;
			}

			UI.DrawPicture(picture, centre, size);
		}

		// ---- One shared project ----

		static Cloud.Item item;
		static int shownPicture;
		static bool warnAboutPort;

		static void OpenItem(Cloud.Item i)
		{
			item = i;
			shownPicture = 0;
			warnAboutPort = false;
			Go(Page.Item);
		}

		static void DrawItem()
		{
			if (item == null) return;
			Cloud.Item i = item;
			float start = left;
			bool sideBySide = pageWidth > 60;
			const float gap = 2;
			float pictureWidth = sideBySide ? (pageWidth - gap) * 0.6f : pageWidth;
			float textWidth = sideBySide ? pageWidth - gap - pictureWidth : pageWidth;
			float top = y;

			// Left: the pictures and what the author wrote.
			Vector2 pictureSize = new(pictureWidth, pictureWidth * 9 / 16);
			shownPicture = Mathf.Clamp(shownPicture, 0, Mathf.Max(0, i.Pictures.Length - 1));
			DrawPicture(i, shownPicture, false, new Vector2(left, y), pictureSize, true);
			y -= pictureSize.y + 0.6f;
			if (i.Pictures.Length > 1)
			{
				const float thumbGap = 0.6f;
				Vector2 thumb = new((pictureWidth - thumbGap * (Cloud.MaxPictures - 1)) / Cloud.MaxPictures, 0);
				thumb.y = thumb.x * 9 / 16;
				for (int p = 0; p < i.Pictures.Length; p++)
				{
					Vector2 pos = new(left + p * (thumb.x + thumbGap), y);
					if (PressAt(string.Empty, Toggle(p == shownPicture), pos, thumb)) shownPicture = p;
					DrawPicture(i, p, true, pos + new Vector2(0.18f, -0.18f), thumb - Vector2.one * 0.36f, false);
				}

				y -= thumb.y + 0.6f;
			}

			if (sideBySide)
			{
				DrawAbout();
				float aboutEnds = y;
				left = start + pictureWidth + gap;
				y = top;
				DrawFacts();
				left = start;
				y = Mathf.Min(y, aboutEnds);
			}
			else
			{
				DrawFacts();
				DrawAbout();
			}

			void DrawAbout()
			{
				if (i.About.Length == 0) return;
				y -= 0.6f;
				QuoteParagraph(i.About, 0.6f, SandwiredUI.SecondaryText, pictureWidth);
				y -= 0.6f;
			}

			void DrawFacts()
			{
				QuoteParagraph(i.Title, 0.92f, Color.white, textWidth, true);
				QuoteParagraph(ByAuthor(i) + "  •  " + i.Date, 0.52f, SandwiredUI.SecondaryText, textWidth);
				string chips = Language.Translate(i.Chips == 1 ? "1 chip" : i.Chips + " chips");
				QuoteParagraph($"{chips}  •  {Language.Translate(Likes(i))}  •  {Language.Translate("opened " + i.Opens)}", 0.52f, SandwiredUI.DimText, textWidth);
				if (i.Mine && StateOf(i) != null) Paragraph(StateOf(i), 0.52f, i.State == "public" ? SandwiredUI.RunningText : SandwiredUI.Gold, textWidth);
				y -= 0.8f;

				bool free = busy == null;
				if (warnAboutPort)
				{
					Paragraph("This project has a PORT chip: while it runs, other programs on this computer can connect to it. Open it only if you trust the author.", 0.54f, SandwiredUI.Gold, textWidth);
					y -= 0.7f;
				}

				if (Press(warnAboutPort ? "OPEN ANYWAY" : "OPEN A COPY", Primary, left, textWidth, free))
				{
					if (i.UsesPort && !warnAboutPort && !i.Mine) warnAboutPort = true;
					else OpenCopy(i);
				}

				NextRow();
				float half = (textWidth - 0.6f) / 2;
				bool canLike = i.State == "public" && !i.Mine;
				if (Press(i.Liked ? "YOU LIKE IT" : "LIKE", Toggle(i.Liked), left, half, free && canLike) && NeedsAccount("Sign in to like projects."))
				{
					Cloud.Like(i, !i.Liked, error =>
					{
						if (error != null) Fail(error);
					});
				}

				if (Press("COPY LINK", Neutral, left + half + 0.6f, half)) CopyLink(i.Code);
				NextRow();
				if (i.Mine)
				{
					if (PressTwice("REMOVE", "REALLY REMOVE?", Quiet, left, textWidth, free))
					{
						busy = "One moment...";
						Cloud.RemoveItem(i, error =>
						{
							if (!Finished(error)) return;
							items.Remove(i);
							if (page == Page.Item && item == i) GoBack();
							Succeed("It is no longer shared.");
						});
					}
				}
				else if (Press("REPORT", Quiet, left, textWidth) && NeedsAccount("Sign in to report a project.")) Go(Page.Report);

				NextRow();
			}
		}

		// Opens the account page if nobody is signed in.
		static bool NeedsAccount(string why)
		{
			if (Cloud.Account.SignedIn) return true;
			Go(Page.Account);
			Fail(why);
			return false;
		}

		static void CopyLink(string code)
		{
			InputHelper.CopyToClipboard(Cloud.LinkTo(code));
			Succeed("The link is copied. Paste it where you want to send it.");
		}

		static void OpenCopy(Cloud.Item i)
		{
			busy = "Fetching the project...";
			Cloud.SaveCopy(i, (error, name) =>
			{
				if (!Finished(error)) return;
				if (UIDrawer.ActiveMenu != UIDrawer.MenuType.MainMenu || page != Page.Item)
				{
					MainMenu.ProjectsChanged = true; // the player went on to something else
					return;
				}

				try
				{
					Main.CreateOrLoadProject(name);
				}
				catch (Exception e)
				{
					Debug.LogException(e);
					UIDrawer.SetActiveMenu(UIDrawer.MenuType.MainMenu);
					MainMenu.ProjectsChanged = true;
					Fail("This project could not be opened.");
				}
			});
		}

		static readonly string[] reasons = { "OFFENSIVE PICTURE OR TEXT", "SOMEONE ELSE'S WORK", "SPAM OR ADVERTISING", "SOMETHING ELSE" };

		static void DrawReport()
		{
			if (item == null) return;
			QuoteParagraph(item.Title, 0.8f, Color.white, ColumnWidth, true);
			Paragraph("What is wrong with this project? A person will look at it.", 0.56f, SandwiredUI.SecondaryText, ColumnWidth);
			y -= 0.8f;
			foreach (string reason in reasons)
			{
				if (Press(reason, Neutral, left, ColumnWidth, busy == null))
				{
					busy = "One moment...";
					Cloud.Report(item, reason, error =>
					{
						if (!Finished(error)) return;
						if (page == Page.Report) GoBack();
						Succeed("Thank you for telling us.");
					});
				}

				NextRow();
			}
		}

		// ---- The account ----

		enum Form
		{
			SignIn,
			Create,
			Recover
		}

		static readonly UIHandle ID_Nick = new("Cloud_Nick");
		static readonly UIHandle ID_Password = new("Cloud_Password");
		static readonly UIHandle ID_NewPassword = new("Cloud_NewPassword");
		static readonly UIHandle ID_RecoveryCode = new("Cloud_RecoveryCode");
		static readonly UIHandle ID_Server = new("Cloud_Server");

		static Form form = Form.SignIn;
		static string recoveryCode;
		static bool showServer;
		static string usage;
		static readonly List<(string name, bool saved)> ownProjects = new();
		static List<Cloud.CloudProject> cloudProjects; // null until the account page reads them

		static void ForgetPasswords()
		{
			foreach (UIHandle id in new[] { ID_Password, ID_NewPassword, ID_RecoveryCode }) UI.GetInputFieldState(id).ClearText();
		}

		static void ForgetSecrets()
		{
			ForgetPasswords();
			recoveryCode = null;
		}

		// Reads again what the account page shows; also after a sync changed the projects.
		public static void RefreshAccount()
		{
			ownProjects.Clear();
			cloudProjects = null;
			if (!Cloud.Account.SignedIn) return;
			foreach (ProjectDescription project in Loader.LoadAllProjectDescriptions().OrderByDescending(p => p.LastSaveTime))
			{
				if (!MainMenu.IsExample(project.ProjectName)) ownProjects.Add((project.ProjectName, Cloud.IsSaved(project.ProjectName)));
			}

			ReadUsage();
		}

		static DateTime? usageAt; // the sync after which it was read

		static void ReadUsage()
		{
			usageAt = Cloud.Sync.LastSync;
			Cloud.Usage((error, bytes, max) =>
			{
				if (error == null) usage = $"{bytes / 1048576f:0.0} / {max / 1048576f:0} MB";
			});
		}

		static void DrawAccount()
		{
			if (Cloud.Account.SignedIn) DrawSignedIn();
			else DrawSignIn();
		}

		static void DrawSignIn()
		{
			float width = ColumnWidth;
			float third = (width - 1) / 3;
			FormTab("SIGN IN", Form.SignIn, 0);
			FormTab("NEW ACCOUNT", Form.Create, 1);
			FormTab("FORGOT PASSWORD", Form.Recover, 2);
			NextRow(1.2f);

			void FormTab(string label, Form value, int place)
			{
				if (!Press(label, Toggle(form == value), left + place * (third + 0.5f), third) || form == value) return;
				form = value;
				notice = null;
				ForgetSecrets();
			}

			Paragraph(form switch
			{
				Form.Create => "Pick a name and a password. No e-mail is needed. Your name is shown with the projects you share.",
				Form.Recover => "Use the recovery code you were given with your account, and choose a new password.",
				_ => "An account keeps your projects the same on every computer and lets you share them. The gallery works without one."
			}, 0.56f, SandwiredUI.SecondaryText, width);
			y -= 0.8f;

			string nick = Field(ID_Nick, "3 to 20 letters, digits, - or _", width, 20, label: "Name").text.Trim();
			string code = form == Form.Recover ? Field(ID_RecoveryCode, "XXXXX-XXXXX-XXXXX-XXXXX", width, 40, label: "Recovery code").text.Trim() : null;
			string password = Field(ID_Password, form == Form.SignIn ? "" : "At least 8 characters", width, 200, UI.InputKind.Password, label: form == Form.Recover ? "New password" : "Password").text;

			bool ready = busy == null && nick.Length >= 3 && password.Length >= (form == Form.SignIn ? 1 : 8) && (form != Form.Recover || code.Length >= 20);
			string label = form switch
			{
				Form.Create => "CREATE ACCOUNT",
				Form.Recover => "SET NEW PASSWORD",
				_ => "SIGN IN"
			};
			bool enter = !layoutPass && InputHelper.IsKeyDownThisFrame(KeyCode.Return) && UI.GetInputFieldState(ID_Password).focused;
			if (Press(label, Primary, left, width, ready) || enter && ready)
			{
				busy = "One moment...";
				if (form == Form.SignIn) Cloud.SignIn(nick, password, error => Entered(error, null));
				else if (form == Form.Create) Cloud.CreateAccount(nick, password, Entered);
				else Cloud.Recover(nick, code, password, Entered);
			}

			NextRow(1.6f);
			DrawServer(width);
		}

		static void Entered(string error, string code)
		{
			if (!Finished(error)) return;
			ForgetSecrets();
			form = Form.SignIn;
			RefreshAccount();
			if (code != null)
			{
				recoveryCode = code;
				Go(Page.RecoveryCode);
			}
			// Signing in was on the way to something else: back to it.
			else if (page == Page.Account && before.Count > 0) GoBack();
		}

		static void DrawServer(float width)
		{
			if (!showServer)
			{
				float buttonWidth = touch ? 20 : 14;
				if (Press("OTHER SERVER", Quiet, left, buttonWidth))
				{
					showServer = true;
					UI.GetInputFieldState(ID_Server).SetText(Cloud.Account.Server, false);
				}

				QuoteAfter(buttonWidth, Cloud.Account.Server);
				NextRow();
				return;
			}

			string server = Field(ID_Server, CloudAccount.DefaultServer, width, 200, label: "The server's address, starting with https:// and ending with /").text.Trim();
			float half = (width - 0.6f) / 2;
			if (Press("USE THIS SERVER", Neutral, left, half, busy == null && CloudAccount.ValidServer(server)))
			{
				Cloud.Account.Server = server;
				Cloud.Account.Save();
				showServer = false;
				items.Clear();
			}

			if (Press("USE THE USUAL ONE", Quiet, left + half + 0.6f, half, busy == null))
			{
				Cloud.Account.Server = CloudAccount.DefaultServer;
				Cloud.Account.Save();
				showServer = false;
				items.Clear();
			}

			NextRow();
		}

		static void QuoteAfter(float buttonWidth, string text)
		{
			string shown = WrapQuote(text, Mathf.Max(8, pageWidth - buttonWidth - 2), 0.5f, false, 1)[0];
			Quote(shown, new Vector2(left + buttonWidth + 1, y - ButtonHeight / 2), 0.5f, SandwiredUI.DimText);
		}

		static void DrawSignedIn()
		{
			float width = pageWidth;
			CloudSync sync = Cloud.Sync;
			if (!layoutPass && sync.LastSync != usageAt) ReadUsage();

			UI.DrawRoundedPanel(new Vector2(left, y), new Vector2(width, ButtonHeight + 1.6f), MobileTheme.PanelCol, Anchor.TopLeft, 0.45f);
			float centre = y - ButtonHeight / 2 - 0.8f;
			Quote(Cloud.Account.Nick, new Vector2(left + 1.2f, centre + (touch ? 1.15f : 0.85f)), 0.8f, Color.white, Anchor.TextCentreLeft, true);
			(string status, Color col) = sync.Current switch
			{
				CloudSync.State.Working => ("Saving your projects...", SandwiredUI.SecondaryText),
				CloudSync.State.Offline or CloudSync.State.Failed => (sync.Error, SandwiredUI.Gold),
				_ when sync.ProjectErrors.Count > 0 => ("Some projects could not be saved.", SandwiredUI.Gold),
				_ when ownProjects.All(p => !p.saved) => ("No project is saved in the cloud yet.", SandwiredUI.SecondaryText),
				_ => ("Everything is saved.", SandwiredUI.RunningText)
			};
			float syncWidth = touch ? 14 : 11;
			Say(MobileTheme.Fit(status, width - syncWidth - 4, 0.5f * Zoom), new Vector2(left + 1.2f, centre - (touch ? 1.25f : 1)), 0.5f, col);
			if (PressAt("SYNC NOW", Neutral, new Vector2(left + width - syncWidth - 0.8f, y - 0.8f), new Vector2(syncWidth, ButtonHeight), !sync.Busy)) sync.Start();
			y -= ButtonHeight + 2.6f;

			Heading("PROJECTS SAVED IN THE CLOUD");
			Paragraph("Projects turned on here are saved in the cloud after every change and appear on your other computers.", 0.52f, SandwiredUI.DimText, width);
			y -= 0.5f;
			if (ownProjects.Count == 0) Paragraph("You have no projects of your own on this computer yet.", 0.56f, SandwiredUI.DimText, width);

			for (int i = 0; i < ownProjects.Count; i++)
			{
				(string name, bool saved) = ownProjects[i];
				float rowHeight = ButtonHeight + 0.5f;
				UI.DrawRoundedPanel(new Vector2(left, y), new Vector2(width, rowHeight), MobileTheme.PanelCol, Anchor.TopLeft);
				bool hasError = sync.ProjectErrors.TryGetValue(name, out string error);
				float buttonWidth = touch ? 12 : 9;
				float textWidth = width - buttonWidth - 2.6f;
				Quote(WrapQuote(name, textWidth, 0.62f, false, 1)[0], new Vector2(left + 1.2f, y - rowHeight * (hasError ? 0.32f : 0.5f)), 0.62f, Color.white);
				if (hasError) Say(MobileTheme.Fit(error, textWidth, 0.48f * Zoom), new Vector2(left + 1.2f, y - rowHeight * 0.72f), 0.48f, SandwiredUI.Gold);

				if (PressAt(saved ? "ON" : "OFF", Toggle(saved), new Vector2(left + width - buttonWidth - 0.25f, y - 0.25f), new Vector2(buttonWidth, ButtonHeight)))
				{
					Cloud.SetSaved(name, !saved);
					ownProjects[i] = (name, !saved);
				}

				y -= rowHeight + 0.35f;
			}

			y -= 0.8f;
			Heading("DELETE FROM THE CLOUD");
			Paragraph("This removes a project from the cloud on every computer. The copy on this computer stays.", 0.52f, SandwiredUI.DimText, width);
			y -= 0.5f;

			if (!layoutPass && cloudProjects == null)
			{
				cloudProjects = new List<Cloud.CloudProject>();
				busy = "Reading the cloud...";
				Cloud.ListProjects((error, list) =>
				{
					busy = null;
					if (error != null) Fail(error);
					else cloudProjects = list.Where(p => !p.Deleted).ToList();
				});
			}

			if (cloudProjects == null || cloudProjects.Count == 0)
			{
				Paragraph("Nothing is kept in the cloud to delete.", 0.56f, SandwiredUI.DimText, width);
			}
			else
			{
				for (int i = 0; i < cloudProjects.Count; i++)
				{
					Cloud.CloudProject p = cloudProjects[i];
					float rowHeight = ButtonHeight + 0.5f;
					UI.DrawRoundedPanel(new Vector2(left, y), new Vector2(width, rowHeight), MobileTheme.PanelCol, Anchor.TopLeft);
					float buttonWidth = touch ? 17 : 13;
					float textWidth = width - buttonWidth - 2.6f;
					Quote(WrapQuote(p.Name, textWidth, 0.62f, false, 1)[0], new Vector2(left + 1.2f, y - rowHeight * 0.5f), 0.62f, Color.white);
					if (PressAt("DELETE FROM CLOUD", Danger, new Vector2(left + width - buttonWidth - 0.25f, y - 0.25f), new Vector2(buttonWidth, ButtonHeight), busy == null))
					{
						string id = p.Id;
						busy = "Deleting...";
						Cloud.DeleteProjectFromCloud(id, error =>
						{
							if (!Finished(error)) return;
							CloudAccount.Active.ForgetDeleted(id);
							CloudAccount.Active.Save();
							cloudProjects.RemoveAll(x => x.Id == id);
							Succeed("Removed from the cloud. It stays on this computer.");
						});
					}

					y -= rowHeight + 0.35f;
				}
			}

			y -= 0.8f;
			Heading("ACCOUNT");
			if (usage != null)
			{
				Say("Used in the cloud", new Vector2(left, y - 0.8f), 0.54f, SandwiredUI.SecondaryText);
				Quote(usage, new Vector2(left + MobileTheme.TextWidth("Used in the cloud", 0.54f * Zoom) + 1, y - 0.8f), 0.54f, Color.white);
				y -= 2.2f;
			}

			float third = (Mathf.Min(width, 60) - 1.2f) / 3;
			if (Press("SIGN OUT", Neutral, left, third, busy == null))
			{
				Cloud.SignOut();
				ownProjects.Clear();
				Succeed("You are signed out. Your projects stay on this computer.");
			}

			if (Press("CHANGE PASSWORD", Neutral, left + third + 0.6f, third, busy == null)) Go(Page.ChangePassword);
			if (Press("DELETE ACCOUNT", Quiet, left + (third + 0.6f) * 2, third, busy == null)) Go(Page.DeleteAccount);
			NextRow();
		}

		static void DrawRecoveryCode()
		{
			if (recoveryCode == null)
			{
				if (!layoutPass) GoBack();
				return;
			}

			float width = ColumnWidth;
			Heading("YOUR RECOVERY CODE");
			Paragraph("Write this code down and keep it safe. It is the only way back into your account if you forget the password, and it is shown only once.", 0.58f, SandwiredUI.SecondaryText, width);
			y -= 0.8f;
			UI.DrawRoundedPanel(new Vector2(left, y), new Vector2(width, 5), MobileTheme.CardCol, Anchor.TopLeft, 0.45f);
			Quote(recoveryCode, new Vector2(left + width / 2, y - 2.5f), 0.95f, Color.white, Anchor.TextCentre, true);
			y -= 6;
			float half = (width - 0.6f) / 2;
			if (Press("COPY", Neutral, left, half))
			{
				InputHelper.CopyToClipboard(recoveryCode);
				Succeed("The code is copied.");
			}

			if (Press("I HAVE WRITTEN IT DOWN", Primary, left + half + 0.6f, half))
			{
				recoveryCode = null;
				GoBack();
				if (page == Page.Account && before.Count > 0) GoBack(); // to where an account was needed
			}

			NextRow();
		}

		static void DrawChangePassword()
		{
			float width = ColumnWidth;
			Heading("CHANGE PASSWORD");
			string password = Field(ID_Password, "", width, 200, UI.InputKind.Password, label: "Current password").text;
			string fresh = Field(ID_NewPassword, "At least 8 characters", width, 200, UI.InputKind.Password, label: "New password").text;
			Paragraph("Your other computers will ask for the new password.", 0.52f, SandwiredUI.DimText, width);
			y -= 0.6f;
			if (Press("CHANGE PASSWORD", Primary, left, width, busy == null && password.Length > 0 && fresh.Length >= 8))
			{
				busy = "One moment...";
				Cloud.ChangePassword(password, fresh, error =>
				{
					if (!Finished(error)) return;
					ForgetSecrets();
					if (page == Page.ChangePassword) GoBack();
					Succeed("The password is changed.");
				});
			}

			NextRow();
		}

		static void DrawDeleteAccount()
		{
			float width = ColumnWidth;
			Heading("DELETE ACCOUNT");
			Paragraph("This removes your account, everything you saved in the cloud and everything you shared. It cannot be undone. The projects on this computer stay.", 0.58f, SandwiredUI.Gold, width);
			y -= 0.6f;
			string password = Field(ID_Password, "", width, 200, UI.InputKind.Password, label: "Password").text;
			if (PressTwice("DELETE MY ACCOUNT", "REALLY DELETE EVERYTHING?", Danger, left, width, busy == null && password.Length > 0))
			{
				busy = "One moment...";
				Cloud.DeleteAccount(password, error =>
				{
					if (!Finished(error)) return;
					ForgetSecrets();
					items.Clear();
					if (page == Page.DeleteAccount) GoBack();
					Succeed("Your account is deleted.");
				});
			}

			NextRow();
		}

		// ---- Sharing a project ----

		static readonly UIHandle ID_Title = new("Cloud_Title");
		static readonly UIHandle ID_About = new("Cloud_About");

		static string shareProject;
		static string shareCode; // of the link made for the project as it is now
		static string shareStamp; // of the project's files when it was made
		static List<string> pictureFiles = new();
		static readonly List<string> chosenPictures = new();

		static void StartSharing(string projectName)
		{
			shareProject = projectName;
			shareCode = null;
			chosenPictures.Clear();
			UI.GetInputFieldState(ID_Title).SetText(projectName, false);
			UI.GetInputFieldState(ID_About).SetText(string.Empty, false);
		}

		static void DrawShare()
		{
			if (shareProject == null) return;
			float width = pageWidth;
			bool free = busy == null;
			string name = shareProject;

			QuoteParagraph(name, 0.9f, Color.white, width, true);
			y -= 0.5f;
			if (!Cloud.Account.SignedIn)
			{
				Paragraph("You need an account to share: a name and a password, no e-mail. Whoever opens your project does not need one.", 0.58f, SandwiredUI.SecondaryText, ColumnWidth);
				y -= 0.6f;
				if (Press("SIGN IN OR CREATE ACCOUNT", Primary, left, ColumnWidth)) Go(Page.Account);
				NextRow();
				return;
			}

			float rowWidth = Mathf.Min(width, 24);

			Heading("LINK");
			Paragraph("Anyone with the link can open a copy of the project as it is now.", 0.54f, SandwiredUI.SecondaryText, width);
			y -= 0.4f;
			if (shareCode == null)
			{
				if (Press("MAKE A LINK", Primary, left, rowWidth, free))
				{
					busy = "Sending the project...";
					shareStamp = CloudSync.Stamp(name);
					Cloud.Share(name, (error, code) =>
					{
						if (Finished(error) && shareProject == name)
						{
							shareCode = code;
							CopyLink(code);
						}
					});
				}
			}
			else
			{
				if (Press("COPY LINK", Neutral, left, rowWidth)) CopyLink(shareCode);
				QuoteAfter(rowWidth, Cloud.LinkTo(shareCode));
			}

			NextRow(1.4f);

			Heading("GALLERY");
			Paragraph("Everyone will see the project here in the game, with your name. The first project of a new author waits until a person has looked at it.", 0.54f, SandwiredUI.SecondaryText, width);
			y -= 0.6f;
			string title = Field(ID_Title, "Title", width, Cloud.MaxTitle, label: "Title").text.Trim();
			string about = Field(ID_About, "What is it, how does it work, what should people try?", width, Cloud.MaxAbout, UI.InputKind.Paragraph, touch ? 13 : 9, "Description").text.Trim();

			Say("Pictures, up to 4. The first one is the cover.", new Vector2(left, y - 0.8f), 0.5f, SandwiredUI.SecondaryText);
			y -= 2f;
			DrawPictureChoice(width);

			if (Press("PUBLISH IN THE GALLERY", Primary, left, Mathf.Min(width, 40), free && title.Length > 0))
			{
				busy = "Sending the project...";
				Cloud.Publish(name, title, about, chosenPictures, (error, state) =>
				{
					if (!Finished(error)) return;
					Succeed(state switch
					{
						"public" => "It is in the gallery now.",
						"hidden" => "Sent. It stays hidden until a person has looked at it.",
						_ => "Sent. It will appear in the gallery once a person has looked at it."
					});
				});
			}

			NextRow();
			Paragraph("Publishing under the same title again replaces the older version.", 0.5f, SandwiredUI.DimText, width);
		}

		static void DrawPictureChoice(float width)
		{
			const float gap = 0.6f;
			int columns = Mathf.Clamp(Mathf.RoundToInt(width / (touch ? 18 : 14)), 2, 6);
			Vector2 size = new((width - gap * (columns - 1)) / columns, 0);
			size.y = size.x * 9 / 16;

			int place = 0;
			if (PressAt("TAKE A PICTURE", Neutral, Place(place++), size, busy == null)) PictureMode.Start(shareProject);
			foreach (string file in pictureFiles)
			{
				Vector2 pos = Place(place++);
				int order = chosenPictures.IndexOf(file);
				if (PressAt(string.Empty, Toggle(order >= 0), pos, size))
				{
					if (order >= 0) chosenPictures.Remove(file);
					else if (chosenPictures.Count < Cloud.MaxPictures) chosenPictures.Add(file);
				}

				const float edge = 0.22f;
				UI.DrawPanel(pos + new Vector2(edge, -edge), size - Vector2.one * (edge * 2), MobileTheme.BarCol, Anchor.TopLeft);
				if (!layoutPass) UI.DrawPicture(Cloud.PictureInFile(file), pos + new Vector2(edge, -edge), size - Vector2.one * (edge * 2), Anchor.TopLeft);
				if (order >= 0) Quote((order + 1).ToString(), pos + new Vector2(1.1f, -1.2f), 0.9f, SandwiredUI.Gold, Anchor.TextCentre, true);
			}

			y -= (place + columns - 1) / columns * (size.y + gap) + 0.4f;
			if (!touch && Application.platform != RuntimePlatform.WebGLPlayer)
			{
				if (Press("PICTURES FOLDER", Quiet, left, 18))
				{
					string folder = SavePaths.GetExportsPath(shareProject);
					Directory.CreateDirectory(folder);
					Main.OpenFolder(folder);
				}

				Say("Pictures put there show up here when you come back to this page.", new Vector2(left + 19, y - ButtonHeight / 2), 0.48f, SandwiredUI.DimText);
				NextRow(1.2f);
			}

			Vector2 Place(int i) => new(left + i % columns * (size.x + gap), y - i / columns * (size.y + gap));
		}
	}
}
