using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using UnityEngine;

namespace DLS.SaveSystem
{
	public class CloudResponse
	{
		public int Status; // the HTTP status; 0 if there was no answer
		public JObject Json;

		public bool Ok => Status is >= 200 and < 300 && Json != null;
		public string Error => (string)Json?["error"] ?? string.Empty;

		// The answer as it came; Json stays null if it is not one of our server's.
		public static CloudResponse Read(int status, string text)
		{
			CloudResponse response = new() { Status = status };
			if (status == 0 || string.IsNullOrEmpty(text)) return response;
			try
			{
				response.Json = ProjectBundle.ReadObject(text);
			}
			catch (JsonException)
			{
				// the sign-in page of a network, say
			}

			return response;
		}
	}

	public interface ICloudTransport
	{
		// Calls done exactly once, on the main thread. body is JSON, or null.
		void Send(string method, string path, string body, Action<CloudResponse> done);
	}

	// Keeps the projects saved in the cloud the same on every computer of an account.
	//
	// The rule above all others: nothing the player made is lost. A project changed in two places
	// is kept in both versions, and one deleted elsewhere stays here as an ordinary project.
	//
	// Update does at most one step a frame, and big projects are read on another thread, so the
	// game keeps running smoothly meanwhile.
	public class CloudSync
	{
		public enum State
		{
			Idle,
			Working,
			Offline,
			Failed
		}

		public State Current { get; private set; } = State.Idle;
		public string Error { get; private set; } = string.Empty;
		public DateTime? LastSync { get; private set; }

		// Projects that could not be saved in the cloud, and why.
		public readonly Dictionary<string, string> ProjectErrors = new(StringComparer.OrdinalIgnoreCase);

		public event Action ProjectsChanged; // projects appeared or changed on this computer
		public event Action SignedOut; // the server no longer knows the token

		// The project open in the editor: it is sent, but never changed under the player's hands.
		public Func<string> OpenProject = () => null;

		// The word added to the name of the cloud's version when both are kept.
		public Func<string> CloudWord = () => "cloud";

		readonly ICloudTransport transport;
		readonly Queue<Action> steps = new();
		readonly Dictionary<string, (string stamp, string fingerprint)> read = new(); // by project name
		Action next; // what the next Update does; null while waiting for an answer
		bool again;
		bool changedProjects;
		int rounds;
		string account;

		public CloudSync(ICloudTransport transport) => this.transport = transport;

		static CloudAccount Account => CloudAccount.Active;
		public bool Busy => Current == State.Working;

		// Starts a sync; if one is under way, another follows it.
		public void Start()
		{
			if (!Account.SignedIn) return;
			if (Busy)
			{
				again = true;
				return;
			}

			rounds = 0;
			Begin();
		}

		public void Update()
		{
			Action step = next;
			next = null;
			if (step != null) Guard(step);
		}

		void Begin()
		{
			again = false;
			rounds++;
			account = Account.Key;
			Current = State.Working;
			Error = string.Empty;
			steps.Clear();
			ProjectErrors.Clear();
			next = () =>
			{
				if (OpenProject() == null) ProjectBundle.CleanStaging();
				foreach (string id in Account.DeletedProjects) steps.Enqueue(() => DeleteInCloud(id));
				steps.Enqueue(ListProjects);
				Next();
			};
		}

		void Next()
		{
			if (steps.Count > 0)
			{
				next = steps.Dequeue();
				return;
			}

			LastSync = DateTime.Now;
			Finish(State.Idle);
			// Twice more at most: a project that keeps changing is sent by the next sync.
			if (again && rounds < 3) Begin();
		}

		void Finish(State state, string error = "")
		{
			steps.Clear();
			next = null;
			Current = state;
			Error = error;
			if (!changedProjects) return;
			changedProjects = false;
			ProjectsChanged?.Invoke();
		}

		// A disk error in one step ends the sync, never the game.
		void Guard(Action step)
		{
			try
			{
				step();
			}
			catch (Exception e)
			{
				Debug.LogWarning("Cloud sync stopped: " + e);
				Finish(State.Failed, "A project could not be saved on this computer.");
			}
		}

		// Does slow work that touches nothing but files, then goes on on the main thread.
		void Background<T>(Func<T> work, Action<T> done, Action<Exception> failed)
		{
#if UNITY_WEBGL && !UNITY_EDITOR
			// A browser has no threads for this.
			T result;
			try
			{
				result = work();
			}
			catch (Exception e)
			{
				failed(e);
				return;
			}

			done(result);
#else
			Task<T> task = Task.Run(work);
			next = Wait;

			void Wait()
			{
				if (!task.IsCompleted) next = Wait;
				else if (task.IsFaulted) failed(task.Exception.InnerException);
				else done(task.Result);
			}
#endif
		}

		// Sends a request and goes on with done, unless the answer ends the sync.
		void Send(string method, string path, string body, Action<CloudResponse> done) => transport.Send(method, path, body, response => next = () =>
		{
			// Signed out, or in to another account, while waiting.
			if (Account.Key != account)
			{
				Finish(State.Idle);
				return;
			}

			if (response.Status == 401)
			{
				Account.Token = null;
				Account.Save();
				Finish(State.Failed, "Sign in again to use the cloud.");
				SignedOut?.Invoke();
			}
			else if (response.Status is 0 or 429 or >= 500 || response.Json == null) Finish(State.Offline, "Can't reach the cloud. Your projects are saved on this computer.");
			else done(response);
		});

		void DeleteInCloud(string id) => Send("DELETE", "projects/" + id, null, response =>
		{
			if (response.Ok || response.Status == 404)
			{
				Account.ForgetDeleted(id);
				Account.Save();
			}

			Next();
		});

		class Remote
		{
			public string Id;
			public string Name;
			public int Revision;
			public bool Deleted;
		}

		void ListProjects() => Send("GET", "projects", null, response =>
		{
			if (!response.Ok)
			{
				Finish(State.Failed, Explain(response));
				return;
			}

			Dictionary<string, Remote> remotes = new();
			foreach (JToken p in (JArray)response.Json["projects"])
			{
				Remote remote = new() { Id = (string)p["id"], Name = (string)p["name"], Revision = (int)p["rev"], Deleted = (bool)p["deleted"] };
				remotes[remote.Id] = remote;
			}

			HashSet<string> here = new();
			foreach ((string name, CloudLink link) in LinkedProjects(account))
			{
				// A folder copied by hand has the link of the original: it is a project of its own.
				if (!here.Add(link.Id))
				{
					CloudLink.Remove(name);
					continue;
				}

				remotes.TryGetValue(link.Id, out Remote remote);
				steps.Enqueue(() => Compare(name, link.Id, remote));
			}

			foreach (Remote remote in remotes.Values)
			{
				if (!remote.Deleted && !here.Contains(remote.Id) && !Account.DeletedProjects.Contains(remote.Id)) steps.Enqueue(() => Download(remote, bundle => SaveNew(remote, bundle)));
			}

			Next();
		});

		public static IEnumerable<(string name, CloudLink link)> LinkedProjects(string account)
		{
			if (account == null || !Directory.Exists(SavePaths.ProjectsPath)) yield break;
			foreach (string folder in Directory.GetDirectories(SavePaths.ProjectsPath).OrderBy(f => f, StringComparer.Ordinal))
			{
				string name = Path.GetFileName(folder);
				CloudLink link = CloudLink.Load(name);
				if (link != null && link.Account == account && Loader.ProjectExists(name)) yield return (name, link);
			}
		}

		bool IsOpen(string projectName) => string.Equals(OpenProject(), projectName, StringComparison.OrdinalIgnoreCase);

		// The link of a project, if it is still the one a step was planned for. It may have been
		// deleted, renamed or taken out of the cloud since; then the next sync sees it as it is.
		CloudLink StillLinked(string name, string id)
		{
			CloudLink link = Loader.ProjectExists(name) ? CloudLink.Load(name) : null;
			if (link != null && link.Id == id) return link;
			again = true;
			return null;
		}

		// Changes whenever a file of the project, or a global chip, does.
		public static string Stamp(string name)
		{
			StringBuilder stamp = new();
			foreach (string folder in new[] { SavePaths.GetProjectPath(name), SavePaths.GlobalChipsPath })
			{
				if (!Directory.Exists(folder)) continue;
				foreach (FileInfo file in new DirectoryInfo(folder).GetFiles("*", SearchOption.AllDirectories).OrderBy(f => f.FullName, StringComparer.Ordinal))
				{
					if (file.Name != CloudLink.FileName) stamp.Append(file.FullName).Append('|').Append(file.Length).Append('|').Append(file.LastWriteTimeUtc.Ticks).Append('\n');
				}
			}

			return stamp.ToString();
		}

		void Compare(string name, string id, Remote remote)
		{
			if (StillLinked(name, id) == null)
			{
				Next();
				return;
			}

			(string stamp, string fingerprint) before = read.TryGetValue(name, out (string, string) known) ? known : default;
			Background(() =>
			{
				string stamp = Stamp(name);
				return stamp == before.stamp ? before : (stamp, ProjectBundle.FromProject(name).Fingerprint());
			}, now =>
			{
				read[name] = now;
				Decide(name, id, remote, now.Item2);
			}, e =>
			{
				// Damaged here. What is in the cloud stays as it is.
				Debug.LogWarning($"Project '{name}' could not be read for the cloud: {e.Message}");
				ProjectErrors[name] = "This project is damaged on this computer.";
				Next();
			});
		}

		void Decide(string name, string id, Remote remote, string fingerprint)
		{
			CloudLink link = StillLinked(name, id);
			if (link == null)
			{
				Next();
				return;
			}

			bool changed = link.Revision == 0 || fingerprint != link.Fingerprint || name != link.Name;
			if (remote == null && link.Revision > 0 || remote is { Deleted: true } && !changed)
			{
				// Deleted on another computer. Here it stays, as a project of this computer only.
				CloudLink.Remove(name);
				changedProjects = true;
				Next();
			}
			else if (remote == null || remote.Deleted || remote.Revision == link.Revision)
			{
				if (changed) Upload(name, link, remote?.Revision ?? 0);
				else Next();
			}
			else if (!changed)
			{
				if (IsOpen(name)) Next(); // when it is closed
				else Download(remote, theirs => ReplaceLocal(name, remote, theirs, fingerprint));
			}
			else Download(remote, theirs => KeepBoth(name, link, remote, theirs, fingerprint));
		}

		void Upload(string name, CloudLink link, int baseRevision)
		{
			string nameThere = link.NameThere(name);
			Background(() =>
			{
				ProjectBundle bundle = ProjectBundle.FromProject(name).Checked();
				return (body: $"{{\"name\":{JsonConvert.ToString(nameThere)},\"base_rev\":{baseRevision},\"bundle\":{bundle.ToJson()}}}", fingerprint: bundle.Fingerprint());
			}, sent => Send("PUT", "projects/" + link.Id, sent.body, response =>
			{
				if (response.Ok)
				{
					// The player may have renamed or deleted it in the meantime.
					if (StillLinked(name, link.Id) != null)
					{
						link.Revision = (int)response.Json["rev"];
						link.Fingerprint = sent.fingerprint;
						link.Name = name;
						link.CloudName = nameThere;
						link.Save(name);
					}
				}
				else if (response.Error == "conflict") again = true; // another computer was faster
				else ProjectErrors[name] = Explain(response);

				Next();
			}), e =>
			{
				Debug.LogWarning($"Project '{name}' could not be read for the cloud: {e.Message}");
				ProjectErrors[name] = e is InvalidDataException ? e.Message : "This project is damaged on this computer.";
				Next();
			});
		}

		void Download(Remote remote, Action<ProjectBundle> done) => Send("GET", "projects/" + remote.Id, null, response =>
		{
			if (!response.Ok)
			{
				Next(); // deleted in the meantime
				return;
			}

			Background(() => ProjectBundle.Parse(response.Json["bundle"] as JObject), bundle =>
			{
				remote.Revision = (int)response.Json["rev"];
				remote.Name = (string)response.Json["name"];
				done(bundle);
			}, e =>
			{
				ProjectErrors[remote.Name] = e.Message;
				Next();
			});
		});

		void SaveNew(Remote remote, ProjectBundle bundle)
		{
			CloudLink link = new() { Account = account, Id = remote.Id };
			string name = bundle.SaveAsNew(remote.Name, CloudWord(), link);
			NoteSame(name, link, remote);
			changedProjects = true;
			Next();
		}

		void ReplaceLocal(string name, Remote remote, ProjectBundle bundle, string fingerprint)
		{
			// Opened, changed or deleted while the new version was on its way.
			CloudLink link = StillLinked(name, remote.Id);
			if (link == null || IsOpen(name) || ProjectBundle.FromProject(name).Fingerprint() != fingerprint)
			{
				if (!IsOpen(name)) again = true; // else when it is closed
				Next();
				return;
			}

			bundle.Replace(name, link);
			// Renamed on the other computer.
			if (remote.Name != link.CloudName && !Loader.ProjectExists(remote.Name) && ProjectBundle.CleanProjectName(remote.Name) == remote.Name)
			{
				Saver.MoveProjectFolder(name, remote.Name);
				name = remote.Name;
			}

			NoteSame(name, link, remote);
			changedProjects = true;
			Next();
		}

		// Changed here and elsewhere. The cloud's version becomes a second project, also saved in
		// the cloud; the one here stays as it is and is the newest version of the first.
		void KeepBoth(string name, CloudLink link, Remote remote, ProjectBundle theirs, string fingerprint)
		{
			if (theirs.Fingerprint() != fingerprint)
			{
				CloudLink copyLink = CloudLink.New(account);
				string copy = theirs.SaveAsNew(remote.Name, CloudWord(), copyLink);
				changedProjects = true;
				steps.Enqueue(() => Compare(copy, copyLink.Id, null));
			}

			Upload(name, link, remote.Revision);
		}

		static void NoteSame(string name, CloudLink link, Remote remote)
		{
			link.Revision = remote.Revision;
			link.Name = name;
			link.CloudName = remote.Name;
			link.Fingerprint = ProjectBundle.FromProject(name).Fingerprint();
			link.Save(name);
		}

		// What the server said, for the player.
		public static string Explain(CloudResponse response) => response.Error switch
		{
			"no_room" => "There is no room left in your cloud. Delete something from it first.",
			"too_many_projects" => "You have as many projects in the cloud as it can hold.",
			"too_many_items" => "You have shared as many projects as the cloud can hold.",
			"server_full" => "The cloud is full. Try again later.",
			"too_big" => "This project is too big for the cloud.",
			"bad_project" => (string)response.Json["detail"] == "too big" ? "This project is too big for the cloud." : "The cloud does not accept this project.",
			"bad_image" => "The cloud does not accept this picture.",
			"nick_taken" => "This name is taken.",
			"bad_nick" => "A name has 3 to 20 letters, digits, - or _.",
			"weak_password" => "A password needs at least 8 characters.",
			"wrong_login" => "Wrong name or password.",
			"wrong_code" => "Wrong name or recovery code.",
			"blocked" => "This account is blocked.",
			"not_found" => "There is no such project.",
			"login" => "Sign in again to use the cloud.",
			"too_many" => "Too many attempts. Try again later.",
			_ => response.Status is 0 or >= 500 || response.Json == null ? "Can't reach the cloud. Try again later." : "The cloud did not accept this."
		};
	}
}
