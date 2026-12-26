using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using UnityEngine;

namespace DLS.SaveSystem
{
	// Who is signed in to the cloud on this computer. The file holds a token the server gave out,
	// never the password; signing out makes it worthless.
	public class CloudAccount
	{
		public const string DefaultServer = "https://nea.ovh/api/sandwired/";

		public string Server = DefaultServer;
		public string Nick;
		public string Token;

		// Projects deleted on this computer, still kept in the cloud: the account and the id.
		// They are not downloaded again here; deleting them in the cloud is a separate choice.
		readonly List<(string account, string id)> deleted = new();

		public bool SignedIn => !string.IsNullOrEmpty(Token) && !string.IsNullOrEmpty(Nick);

		// Tells apart the accounts a project can be saved to.
		public string Key => SignedIn ? $"{Nick.ToLowerInvariant()}@{Server}" : null;

		static string FilePath => Path.Combine(SavePaths.AllData, "Cloud.json");

		public string[] DeletedProjects => deleted.Where(d => d.account == Key).Select(d => d.id).ToArray();
		public void ForgetDeleted(string id) => deleted.RemoveAll(d => d.account == Key && d.id == id);
		void AddDeleted(string account, string id) => deleted.Add((account, id));

		public static CloudAccount Load()
		{
			CloudAccount account = new();
			try
			{
				if (!File.Exists(FilePath)) return account;
				JObject json = JObject.Parse(File.ReadAllText(FilePath));
				string server = (string)json["Server"];
				if (ValidServer(server)) account.Server = server;
				account.Nick = (string)json["Nick"];
				account.Token = (string)json["Token"];
				foreach (JToken entry in json["Deleted"] as JArray ?? new JArray()) account.AddDeleted((string)entry["Account"], (string)entry["Id"]);
			}
			catch (Exception e)
			{
				Debug.LogWarning("Could not read the cloud account: " + e.Message); // the player signs in again
			}

			return account;
		}

		public void Save()
		{
			JObject json = new()
			{
				{ "Server", Server },
				{ "Nick", Nick },
				{ "Token", Token },
				{ "Deleted", new JArray(deleted.Select(d => new JObject { { "Account", d.account }, { "Id", d.id } })) }
			};
			SavePaths.EnsureDirectoryExists(SavePaths.AllData);
			string temporary = FilePath + ".tmp";
			File.WriteAllText(temporary, json.ToString(Formatting.Indented));
			if (File.Exists(FilePath)) File.Delete(FilePath);
			File.Move(temporary, FilePath);
			WebStorage.MarkDirty();
		}

		// Only encrypted connections, except to a server on the same computer.
		public static bool ValidServer(string server) =>
			Uri.TryCreate(server, UriKind.Absolute, out Uri uri) && server.EndsWith("/", StringComparison.Ordinal) &&
			(uri.Scheme == Uri.UriSchemeHttps || uri.Scheme == Uri.UriSchemeHttp && uri.IsLoopback);

		// The account in use. Saver tells it about deleted projects through CloudLink.
		static CloudAccount active;
		public static CloudAccount Active => active ??= Load();
		public static void Reload() => active = null;

		internal static void NoteDeleted(CloudLink link)
		{
			Active.AddDeleted(link.Account, link.Id);
			Active.Save();
		}
	}

	// The code of a shared project, ABCD-EFGH, as people type and paste it.
	public static class ShareCode
	{
		const string Pattern = "([2-9A-HJ-NP-Z]{4})[- ]?([2-9A-HJ-NP-Z]{4})";
		static readonly Regex alone = new($"^{Pattern}$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
		static readonly Regex inAddress = new($"[?&][kp]={Pattern}(?:[&#]|$)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

		// The code in a text that is a code or a link with one; null if there is none.
		public static string Find(string text) => Make(alone.Match((text ?? string.Empty).Trim())) ?? InAddress(text);

		public static string InAddress(string address) => Make(inAddress.Match((address ?? string.Empty).Trim()));

		static string Make(Match match) => match.Success ? $"{match.Groups[1].Value}-{match.Groups[2].Value}".ToUpperInvariant() : null;
	}

	// Ties a project's folder to its copy in the cloud. It is a file in that folder, so it goes
	// along when the project is renamed.
	public class CloudLink
	{
		internal const string FileName = "Cloud.json";

		public string Account;     // CloudAccount.Key
		public string Id;
		public int Revision;       // the cloud's version this folder was last the same as; 0: never sent
		public string Fingerprint; // of the project at that time
		public string Name;        // and its name
		public string CloudName;   // its name in the cloud: another one if that was taken here

		// A project the player has not renamed here keeps its name in the cloud.
		public string NameThere(string nameNow) => nameNow == Name && !string.IsNullOrEmpty(CloudName) ? CloudName : nameNow;

		public static CloudLink New(string account) => new() { Account = account, Id = Guid.NewGuid().ToString("N") };

		public void Write(string projectFolder)
		{
			JObject json = new() { { "Account", Account }, { "Id", Id }, { "Revision", Revision }, { "Fingerprint", Fingerprint }, { "Name", Name }, { "CloudName", CloudName } };
			File.WriteAllText(Path.Combine(projectFolder, FileName), json.ToString(Formatting.Indented));
			WebStorage.MarkDirty();
		}

		public void Save(string projectName) => Write(SavePaths.GetProjectPath(projectName));

		// Null if the project is not in the cloud.
		public static CloudLink Load(string projectName)
		{
			try
			{
				string path = Path.Combine(SavePaths.GetProjectPath(projectName), FileName);
				if (!File.Exists(path)) return null;
				JObject json = JObject.Parse(File.ReadAllText(path));
				CloudLink link = new()
				{
					Account = (string)json["Account"],
					Id = (string)json["Id"],
					Revision = (int?)json["Revision"] ?? 0,
					Fingerprint = (string)json["Fingerprint"],
					Name = (string)json["Name"],
					CloudName = (string)json["CloudName"]
				};
				return string.IsNullOrEmpty(link.Id) || string.IsNullOrEmpty(link.Account) ? null : link;
			}
			catch (Exception)
			{
				return null;
			}
		}

		public static void Remove(string projectName)
		{
			string path = Path.Combine(SavePaths.GetProjectPath(projectName), FileName);
			if (!File.Exists(path)) return;
			File.Delete(path);
			WebStorage.MarkDirty();
		}

		// Called by Saver before a project goes to the deleted ones: the copy in the cloud stays,
		// but is not downloaded again on this computer.
		internal static void OnProjectDeleted(string projectName)
		{
			CloudLink link = Load(projectName);
			if (link == null) return;
			CloudAccount.NoteDeleted(link); // even if never sent: it may be on its way right now
			Remove(projectName);
		}
	}
}
