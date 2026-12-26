using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using DLS.Graphics;
using DLS.SaveSystem;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using UnityEngine;
using UnityEngine.Networking;

namespace DLS.Game
{
	// The game's side of the cloud: the account, sharing by link and the gallery of other people's
	// projects. Saving projects is CloudSync's work; this starts it at the right moments.
	//
	// Nothing is sent anywhere until the player signs in, opens the gallery or enters a code.
	public static class Cloud
	{
		// A project someone shared.
		public class Item
		{
			public string Code;
			public string Title;
			public string About;
			public string Author;
			public string State; // public, link, pending, rejected or hidden
			public string Date;
			public int Chips;
			public int Opens;
			public int Likes;
			public bool Liked;
			public bool UsesPort;
			public (string id, int width, int height)[] Pictures;

			public bool Mine => Account.SignedIn && string.Equals(Author, Account.Nick, StringComparison.OrdinalIgnoreCase);
		}

		public const int MaxTitle = 60;
		public const int MaxAbout = 2000;
		public const int MaxPictures = 4;
		const int MaxPictureSide = 1280;

		public static CloudAccount Account => CloudAccount.Active;
		public static readonly CloudSync Sync = new(new Transport());

		// ---- Requests ----

		sealed class Waiting
		{
			public UnityWebRequest Request;
			public Action<UnityWebRequest> Done;
		}

		static readonly List<Waiting> waiting = new();
		static readonly List<Func<bool>> background = new(); // each is asked every frame until it is done

		sealed class Transport : ICloudTransport
		{
			public void Send(string method, string path, string body, Action<CloudResponse> done) => Call(method, path, body, done);
		}

		// done is called exactly once, from Update.
		static void Request(string method, string path, string body, bool signed, Action<UnityWebRequest> done)
		{
			UnityWebRequest request = new(Account.Server + path, method)
			{
				downloadHandler = new DownloadHandlerBuffer(),
				redirectLimit = 0, // the token is for this server only
				timeout = body is { Length: > 100_000 } ? 300 : 60
			};
			if (body != null) request.uploadHandler = new UploadHandlerRaw(Encoding.UTF8.GetBytes(body)) { contentType = "application/json" };
			if (signed && Account.SignedIn) request.SetRequestHeader("Authorization", "Bearer " + Account.Token);
			waiting.Add(new Waiting { Request = request, Done = done });
			request.SendWebRequest();
		}

		static void Call(string method, string path, string body, Action<CloudResponse> done) => Request(method, path, body, true, request =>
		{
			int status = request.result == UnityWebRequest.Result.ConnectionError ? 0 : (int)request.responseCode;
			done(CloudResponse.Read(status, request.downloadHandler.text));
		});

		// Like Call, for what the player is waiting for; error is null if it went well.
		static void Ask(string method, string path, JObject body, Action<string, JObject> done) => AskText(method, path, body?.ToString(Formatting.None), done);

		static void AskText(string method, string path, string body, Action<string, JObject> done)
		{
			bool signed = Account.SignedIn;
			Call(method, path, body, response =>
			{
				if (response.Status == 401 && response.Error == "login" && signed)
				{
					// The token is no longer good. The gallery can be read without one.
					Forget();
					if (method == "GET" && !path.StartsWith("my/", StringComparison.Ordinal) && path != "me")
					{
						AskText(method, path, body, done);
						return;
					}
				}

				string error = response.Ok ? null : CloudSync.Explain(response);
				try
				{
					done(error, response.Json);
				}
				catch (Exception e) when (e is ArgumentException or InvalidCastException or FormatException or NullReferenceException or OverflowException)
				{
					Debug.LogWarning("Unexpected answer from the cloud: " + e);
					done("The cloud answered in a way this version does not understand.", null);
				}
			});
		}

		static void InBackground<T>(Func<T> work, Action<T> done, Action<Exception> failed)
		{
#if UNITY_WEBGL && !UNITY_EDITOR
			// A browser has no threads for this; the next frame, so a "one moment" shows first.
			int start = Time.frameCount + 2;
			background.Add(() =>
			{
				if (Time.frameCount < start) return false;
				T result;
				try
				{
					result = work();
				}
				catch (Exception e)
				{
					failed(e);
					return true;
				}

				done(result);
				return true;
			});
#else
			Task<T> task = Task.Run(work);
			background.Add(() =>
			{
				if (!task.IsCompleted) return false;
				if (task.IsFaulted) failed(task.Exception.InnerException);
				else done(task.Result);
				return true;
			});
#endif
		}

		// ---- Every frame ----

		const float DelayAfterSave = 10;
		static int changesSeen;
		static float changedAt = -1;
		static float retryAt = -1;
		static float retryDelay;

		public static void Init()
		{
			Sync.OpenProject = () => UIDrawer.ActiveMenu == UIDrawer.MenuType.MainMenu ? null : Project.ActiveProject?.description.ProjectName;
			Sync.CloudWord = () => Language.IsPolish ? "z chmury" : "cloud";
			Sync.ProjectsChanged += () =>
			{
				MainMenu.ProjectsChanged = true;
				if (CloudScreens.InAccount) CloudScreens.RefreshAccount();
			};
			changesSeen = WebStorage.Changes;
		}

		// The main menu opened: other computers may have saved something.
		public static void OnMenuOpened() => Sync.Start();

		public static void Update()
		{
			for (int i = waiting.Count - 1; i >= 0; i--)
			{
				Waiting w = waiting[i];
				if (!w.Request.isDone) continue;
				waiting.RemoveAt(i);
				using (w.Request) w.Done(w.Request);
			}

			for (int i = background.Count - 1; i >= 0; i--)
			{
				Func<bool> step = background[i];
				if (!step()) continue;
				background.Remove(step);
			}

			// The player's saves, also those made during a sync: it may have read the project before.
			float now = Time.unscaledTime;
			if (WebStorage.Changes != changesSeen) changedAt = now;

			// While the player renames or deletes a project, it stays as it is.
			if (!MainMenu.IsPopupOpen) Sync.Update();
			changesSeen = WebStorage.Changes; // what the sync itself wrote needs no other one

			if (!Account.SignedIn || Sync.Busy) return;
			if (changedAt >= 0 && now - changedAt > DelayAfterSave)
			{
				changedAt = -1;
				Sync.Start();
			}
			else if (Sync.Current != CloudSync.State.Offline)
			{
				retryAt = -1;
				retryDelay = 30;
			}
			else if (retryAt < 0)
			{
				retryAt = now + retryDelay;
				retryDelay = Mathf.Min(retryDelay * 2, 600);
			}
			else if (now > retryAt)
			{
				retryAt = -1;
				Sync.Start();
			}
		}

		// ---- The account ----

		static void Enter(JObject answer)
		{
			Account.Nick = (string)answer["nick"];
			Account.Token = (string)answer["token"];
			Account.Save();
			Sync.Start();
		}

		static void Forget()
		{
			Account.Token = null;
			Account.Save();
		}

		// done gets the error, or null and the recovery code to show the player.
		public static void CreateAccount(string nick, string password, Action<string, string> done) =>
			Ask("POST", "account", new JObject { { "nick", nick }, { "password", password } }, (error, answer) =>
			{
				if (error == null) Enter(answer);
				done(error, error == null ? (string)answer["recovery"] : null);
			});

		public static void SignIn(string nick, string password, Action<string> done) =>
			Ask("POST", "login", new JObject { { "nick", nick }, { "password", password } }, (error, answer) =>
			{
				if (error == null) Enter(answer);
				done(error);
			});

		public static void Recover(string nick, string code, string password, Action<string, string> done) =>
			Ask("POST", "recover", new JObject { { "nick", nick }, { "recovery", code }, { "password", password } }, (error, answer) =>
			{
				if (error == null) Enter(answer);
				done(error, error == null ? (string)answer["recovery"] : null);
			});

		public static void ChangePassword(string password, string newPassword, Action<string> done) =>
			Ask("POST", "password", new JObject { { "password", password }, { "new_password", newPassword } }, (error, _) => done(error));

		public static void SignOut()
		{
			Request("POST", "logout", "{}", true, _ => { });
			Forget();
		}

		public static void DeleteAccount(string password, Action<string> done)
		{
			string key = Account.Key;
			Ask("POST", "account/delete", new JObject { { "password", password } }, (error, _) =>
			{
				if (error == null)
				{
					foreach ((string name, CloudLink _) in CloudSync.LinkedProjects(key).ToArray()) CloudLink.Remove(name);
					Account.Nick = null;
					Forget();
				}

				done(error);
			});
		}

		public static void Usage(Action<string, long, long> done) =>
			Ask("GET", "me", null, (error, answer) => done(error, error == null ? (long)answer["bytes"] : 0, error == null ? (long)answer["max_bytes"] : 0));

		// ---- Saving in the cloud ----

		public static bool IsSaved(string projectName)
		{
			CloudLink link = Account.SignedIn ? CloudLink.Load(projectName) : null;
			return link != null && link.Account == Account.Key;
		}

		// Turning saving off stops syncing this project from this computer; its copy in the cloud
		// and on other computers stays. Deleting it from the cloud is separate.
		public static void SetSaved(string projectName, bool saved)
		{
			if (!Account.SignedIn || IsSaved(projectName) == saved) return;
			if (saved) CloudLink.New(Account.Key).Save(projectName);
			else CloudLink.OnProjectDeleted(projectName);
			Sync.Start();
		}

		public class CloudProject
		{
			public string Id;
			public string Name;
			public int Revision;
			public bool Deleted;
		}

		// The projects kept in the cloud, with their ids; also those of other computers.
		public static void ListProjects(Action<string, List<CloudProject>> done) =>
			Ask("GET", "projects", null, (error, answer) =>
			{
				if (error != null) { done(error, null); return; }
				List<CloudProject> projects = new();
				foreach (JToken p in (JArray)answer["projects"])
				{
					projects.Add(new CloudProject { Id = (string)p["id"], Name = (string)p["name"], Revision = (int)p["rev"], Deleted = (bool)p["deleted"] });
				}

				done(null, projects);
			});

		// Removes a project from the cloud for good; the copy on this computer stays.
		public static void DeleteProjectFromCloud(string id, Action<string> done) =>
			Ask("DELETE", "projects/" + id + "?permanent=1", null, (error, _) => done(error));

		// ---- Sharing ----

		static bool addressRead;

		// The code in the address of the game's page, if it was opened from a link; only once.
		public static string CodeInAddress()
		{
			if (addressRead) return null;
			addressRead = true;
			return Application.platform == RuntimePlatform.WebGLPlayer ? ShareCode.InAddress(Application.absoluteURL) : null;
		}

		// The address to send to someone; on another server than the usual one, only the code.
		public static string LinkTo(string code) => Account.Server == CloudAccount.DefaultServer ? "https://nea.ovh/sandwired/p/?k=" + code : code;

		public static void Share(string projectName, Action<string, string> done) => Send("shares", projectName, projectName, string.Empty, Array.Empty<string>(), (error, answer) => done(error, (string)answer?["code"]));

		// done gets the error, or null and the state of the project in the gallery.
		public static void Publish(string projectName, string title, string about, IReadOnlyList<string> pictureFiles, Action<string, string> done)
		{
			string[] pictures;
			try
			{
				pictures = pictureFiles.Select(PictureToSend).ToArray();
			}
			catch (Exception e)
			{
				Debug.LogWarning("Could not prepare a picture: " + e.Message);
				done("One of the pictures could not be read.", null);
				return;
			}

			Send("gallery", projectName, title, about, pictures, (error, answer) => done(error, (string)answer?["state"]));
		}

		static void Send(string where, string projectName, string title, string about, string[] pictures, Action<string, JObject> done) => InBackground(() =>
		{
			string bundle = ProjectBundle.FromProject(projectName).Checked().ToJson();
			string images = string.Join(",", pictures.Select(p => "\"" + p + "\""));
			return $"{{\"title\":{JsonConvert.ToString(title)},\"about\":{JsonConvert.ToString(about)},\"images\":[{images}],\"bundle\":{bundle}}}";
		}, body => AskText("POST", where, body, done), e =>
		{
			Debug.LogWarning($"Project '{projectName}' could not be shared: {e}");
			done(e is InvalidDataException ? e.Message : "This project is damaged on this computer.", null);
		});

		// ---- The gallery ----

		static Item Read(JToken json) => new()
		{
			Code = (string)json["code"] ?? string.Empty,
			Title = (string)json["title"] ?? string.Empty,
			About = (string)json["about"] ?? string.Empty,
			Author = (string)json["author"] ?? string.Empty,
			State = (string)json["state"] ?? string.Empty,
			Date = DateTimeOffset.FromUnixTimeSeconds((long)json["date"]).LocalDateTime.ToString("yyyy-MM-dd"),
			Chips = (int)json["chips"],
			Opens = (int)json["opens"],
			Likes = (int)json["likes"],
			Liked = (bool)json["liked"],
			UsesPort = (bool)json["uses_port"],
			Pictures = ((JArray)json["images"]).Select(p => ((string)p["id"], (int)p["width"], (int)p["height"])).ToArray()
		};

		public static void Gallery(bool mostLiked, string query, int page, Action<string, List<Item>, bool> done) =>
			Ask("GET", $"gallery?sort={(mostLiked ? "top" : "new")}&page={page}&q={Uri.EscapeDataString(query)}", null, (error, answer) =>
				done(error, answer?["items"]?.Select(Read).ToList(), (bool?)answer?["more"] ?? false));

		public static void MyItems(Action<string, List<Item>, bool> done) =>
			Ask("GET", "my/items", null, (error, answer) => done(error, answer?["items"]?.Select(Read).ToList(), false));

		public static void Find(string code, Action<string, Item> done) =>
			Ask("GET", "items/" + code, null, (error, answer) => done(error, error == null ? Read(answer) : null));

		// Saves a copy of someone's project here; done gets the error, or null and its name.
		public static void SaveCopy(Item item, Action<string, string> done) => Ask("GET", $"items/{item.Code}/project", null, (error, answer) =>
		{
			if (error != null)
			{
				done(error, null);
				return;
			}

			InBackground(() => ProjectBundle.Parse(answer["bundle"] as JObject), bundle =>
			{
				string name;
				try
				{
					bundle.Project.LastSaveTime = DateTime.Now; // new here, so among the latest in the list
					name = bundle.SaveAsNew(item.Title);
				}
				catch (Exception e)
				{
					Debug.LogWarning("Could not save a shared project: " + e);
					done("The project could not be saved on this computer.", null);
					return;
				}

				done(null, name);
			}, e => done(e is InvalidDataException ? e.Message : "This project is damaged.", null));
		});

		public static void Like(Item item, bool on, Action<string> done) => Ask("POST", $"items/{item.Code}/like", new JObject { { "on", on } }, (error, answer) =>
		{
			if (error == null)
			{
				item.Liked = (bool)answer["liked"];
				item.Likes = (int)answer["likes"];
			}

			done(error);
		});

		public static void Report(Item item, string reason, Action<string> done) => Ask("POST", $"items/{item.Code}/report", new JObject { { "reason", reason } }, (error, _) => done(error));
		public static void RemoveItem(Item item, Action<string> done) => Ask("DELETE", "items/" + item.Code, null, (error, _) => done(error));

		// ---- Pictures ----

		sealed class Picture
		{
			public Texture2D Texture; // null until it is here, and if it could not be loaded
			public int UsedFrame;
			public int Bytes;
		}

		static readonly Dictionary<string, Picture> pictures = new();
		const int MaxPictureBytes = 80 * 1024 * 1024;
		const int MaxPicturesAtOnce = 6;
		static int picturesLoading;

		// A picture of a shared project, or null while it is on its way. Call every frame it shows.
		public static Texture PictureOf(Item item, int index, bool small)
		{
			if (index < 0 || index >= item.Pictures.Length) return null;
			string path = $"items/{item.Code}/images/{item.Pictures[index].id}{(small ? "?small=1" : string.Empty)}";
			return Remember(path, picture =>
			{
				picturesLoading++;
				Request("GET", path, null, true, request =>
				{
					picturesLoading--;
					if (request.result == UnityWebRequest.Result.Success) Decode(picture, request.downloadHandler.data);
				});
			}, picturesLoading < MaxPicturesAtOnce);
		}

		// Pictures that could not be loaded are tried again.
		public static void RetryPictures()
		{
			if (picturesLoading > 0) return;
			foreach (string key in pictures.Where(p => p.Value.Texture == null).Select(p => p.Key).ToArray()) pictures.Remove(key);
		}

		// A picture file of the player's.
		public static Texture PictureInFile(string file) => Remember("file:" + file, picture =>
		{
			try
			{
				Decode(picture, File.ReadAllBytes(file));
				Shrink(picture, 400);
			}
			catch (Exception e)
			{
				Debug.LogWarning("Could not read a picture: " + e.Message);
			}
		}, lastFileRead != Time.frameCount);

		static int lastFileRead;

		public static void ForgetFilePictures()
		{
			foreach (string key in pictures.Keys.Where(k => k.StartsWith("file:", StringComparison.Ordinal)).ToArray()) Drop(key);
		}

		static void Drop(string key)
		{
			if (pictures[key].Texture != null) UnityEngine.Object.Destroy(pictures[key].Texture);
			pictures.Remove(key);
		}

		static Texture Remember(string key, Action<Picture> load, bool mayLoad)
		{
			if (!pictures.TryGetValue(key, out Picture picture))
			{
				if (!mayLoad) return null;
				lastFileRead = Time.frameCount;
				MakeRoom();
				pictures[key] = picture = new Picture();
				load(picture);
			}

			picture.UsedFrame = Time.frameCount;
			return picture.Texture;
		}

		// Lets the pictures go that have not been on the screen for longest.
		static void MakeRoom()
		{
			long bytes = pictures.Values.Sum(p => (long)p.Bytes);
			foreach (string key in pictures.Where(p => p.Value.UsedFrame < Time.frameCount - 2 && p.Value.Texture != null).OrderBy(p => p.Value.UsedFrame).Select(p => p.Key).ToArray())
			{
				if (bytes < MaxPictureBytes) return;
				bytes -= pictures[key].Bytes;
				Drop(key);
			}
		}

		static void Decode(Picture picture, byte[] data)
		{
			Texture2D texture = new(2, 2, TextureFormat.RGB24, true);
			if (!texture.LoadImage(data) || texture.width > 8192 || texture.height > 8192)
			{
				UnityEngine.Object.Destroy(texture);
				return;
			}

			Keep(picture, texture);
		}

		static void Keep(Picture picture, Texture2D texture)
		{
			texture.wrapMode = TextureWrapMode.Clamp;
			texture.filterMode = FilterMode.Trilinear;
			picture.Texture = texture;
			picture.Bytes = texture.width * texture.height * 4;
		}

		static void Shrink(Picture picture, int side)
		{
			if (picture.Texture == null || Mathf.Max(picture.Texture.width, picture.Texture.height) <= side) return;
			Texture2D large = picture.Texture;
			Keep(picture, Scaled(large, side));
			UnityEngine.Object.Destroy(large);
		}

		// A copy whose longer side is at most this long.
		static Texture2D Scaled(Texture source, int side)
		{
			float scale = Mathf.Min(1, side / (float)Mathf.Max(source.width, source.height));
			int width = Mathf.Max(1, Mathf.RoundToInt(source.width * scale));
			int height = Mathf.Max(1, Mathf.RoundToInt(source.height * scale));
			RenderTexture target = RenderTexture.GetTemporary(width, height, 0, RenderTextureFormat.ARGB32);
			RenderTexture before = RenderTexture.active;
			UnityEngine.Graphics.Blit(source, target);
			RenderTexture.active = target;
			Texture2D copy = new(width, height, TextureFormat.RGB24, true);
			copy.ReadPixels(new Rect(0, 0, width, height), 0, 0);
			copy.Apply();
			RenderTexture.active = before;
			RenderTexture.ReleaseTemporary(target);
			return copy;
		}

		// A picture file as the server takes it: small enough, without anything a camera or an
		// editor wrote into the file.
		static string PictureToSend(string file)
		{
			Texture2D texture = new(2, 2, TextureFormat.RGB24, true);
			Texture2D scaled = null;
			try
			{
				if (!texture.LoadImage(File.ReadAllBytes(file))) throw new InvalidDataException("not a picture");
				texture.filterMode = FilterMode.Trilinear;
				scaled = Scaled(texture, MaxPictureSide);
				return Convert.ToBase64String(scaled.EncodeToJPG(88));
			}
			finally
			{
				UnityEngine.Object.Destroy(texture);
				if (scaled != null) UnityEngine.Object.Destroy(scaled);
			}
		}

		// The pictures in the project's Exports folder, newest first: the ones taken in the game,
		// and any the player puts there.
		public static List<string> PictureFiles(string projectName)
		{
			string folder = SavePaths.GetExportsPath(projectName);
			if (!Directory.Exists(folder)) return new List<string>();
			return new DirectoryInfo(folder).GetFiles()
				.Where(f => f.Extension.ToLowerInvariant() is ".png" or ".jpg" or ".jpeg" && f.Length < 40_000_000)
				.OrderByDescending(f => f.LastWriteTimeUtc).Select(f => f.FullName).Take(24).ToList();
		}
	}
}
