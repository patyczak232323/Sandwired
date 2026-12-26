using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Text;
using DLS.Description;
using DLS.SaveSystem;
using Newtonsoft.Json.Linq;
using NUnit.Framework;
using UnityEngine;
using static DLS.Tests.ChipBuilder;

namespace DLS.Tests
{
	// Gives every test an empty data folder, and a second one as if on another computer.
	public abstract class CloudTestBase
	{
		static readonly string[] Data = { "Projects", "Deleted Projects", "Global Chips", "Cloud Staging", "Cloud.json" };
		string stash;
		string computer;

		[SetUp]
		public void UseEmptyComputer()
		{
			stash = Path.Combine(Path.GetTempPath(), "sandwired-cloud-" + Guid.NewGuid().ToString("N"));
			Directory.CreateDirectory(SavePaths.AllData);
			computer = "before";
			SwitchTo("A");
		}

		[TearDown]
		public void PutBack()
		{
			SwitchTo("before");
			Directory.Delete(stash, true);
		}

		protected void SwitchTo(string other)
		{
			Move(SavePaths.AllData, Path.Combine(stash, computer));
			Move(Path.Combine(stash, other), SavePaths.AllData);
			computer = other;
			CloudAccount.Reload();

			static void Move(string from, string to)
			{
				Directory.CreateDirectory(from);
				Directory.CreateDirectory(to);
				foreach (string name in Data)
				{
					string source = Path.Combine(from, name);
					if (Directory.Exists(source))
					{
						SaveUtils.CopyDirectory(source, Path.Combine(to, name), true);
						Directory.Delete(source, true);
					}
					else if (File.Exists(source)) File.Move(source, Path.Combine(to, name));
				}
			}
		}

		// ---- Projects to test with ----

		protected static ChipDescription Chip(string name, int inverters = 1, params string[] parts)
		{
			ChipBuilder b = new(name);
			PinAddress a = b.Input("A");
			for (int i = 0; i < inverters; i++) a = NandOutput(b.Nand(a, a));
			b.Wire(a, b.Output("Y"));
			foreach (string part in parts) b.Chip(part);
			ChipDescription d = b.Build();
			d.DLSVersion = "2.1.6";
			d.Displays = Array.Empty<DisplayDescription>();
			return d;
		}

		protected static void SaveProject(string name, params ChipDescription[] chips)
		{
			foreach (ChipDescription chip in chips) Saver.SaveChip(chip, name);
			Saver.SaveProjectDescription(new ProjectDescription
			{
				ProjectName = name,
				CreationTime = DateTime.Now,
				AllCustomChipNames = chips.Select(c => c.Name).ToArray(),
				StarredList = new List<StarredItem>(),
				ChipCollections = new List<ChipCollection> { new("MINE", chips.Select(c => c.Name).ToArray()) }
			});
		}

		protected static string[] Projects() => Directory.Exists(SavePaths.ProjectsPath)
			? Directory.GetDirectories(SavePaths.ProjectsPath).Select(Path.GetFileName).OrderBy(n => n, StringComparer.Ordinal).ToArray()
			: Array.Empty<string>();

		protected static int Inverters(string project, string chip = "INV") => Loader.LoadProjectChipDescription(project, chip).SubChips.Length;
	}

	// Projects as one piece of JSON, also from people nobody knows.
	public class ProjectBundleTests : CloudTestBase
	{
		static string Program(string project, string file) => Path.Combine(SavePaths.GetProjectPath(project), "Programs", file);

		static void SaveFullProject(string name)
		{
			ChipDescription memory = Chip("MEMORY", 1, "ROM 256×16");
			memory.SubChips[^1].InternalData = new uint[256];
			memory.SubChips[^1].RomFile = "game.v2.hex";
			SaveProject(name, Chip("INV"), Chip("TWICE", 2, "INV", "SHARED"), memory);
			Saver.SaveGlobalChip(Chip("SHARED", 3, "DEEPER"));
			Saver.SaveGlobalChip(Chip("DEEPER", 4));
			Saver.SaveGlobalChip(Chip("UNUSED", 5));
			Directory.CreateDirectory(Path.GetDirectoryName(Program(name, "x")));
			File.WriteAllText(Program(name, "game.v2.hex"), "1 2 3");
			File.WriteAllText(Program(name, "private.txt"), "my notes");
			Saver.SaveChipTests(new ChipTestSuite { ChipName = "INV", InputNames = new[] { "A" }, OutputNames = new[] { "Y" }, Inputs = new[] { new uint[] { 0 } }, Outputs = new[] { new uint[] { 1 } } }, name);
		}

		[Test]
		public void CarriesEverythingAProjectNeedsAndNothingElse()
		{
			SaveFullProject("Full");
			ProjectBundle bundle = ProjectBundle.Parse(ProjectBundle.FromProject("Full").Checked().ToJson());

			Assert.That(bundle.Chips.Select(c => c.Name), Is.EquivalentTo(new[] { "INV", "TWICE", "MEMORY" }));
			Assert.That(bundle.GlobalChips.Select(c => c.Name), Is.EquivalentTo(new[] { "SHARED", "DEEPER" }));
			Assert.That(bundle.Programs.Select(p => p.name), Is.EqualTo(new[] { "game.v2.hex" }));
			Assert.That(bundle.Tests.Single().ChipName, Is.EqualTo("INV"));
			Assert.That(bundle.Fingerprint(), Is.EqualTo(ProjectBundle.FromProject("Full").Fingerprint()));

			SwitchTo("B");
			Assert.That(bundle.SaveAsNew("Full"), Is.EqualTo("Full"));
			ProjectDescription project = Loader.LoadProjectDescription("Full");
			Assert.That(project.AllCustomChipNames, Is.EquivalentTo(new[] { "INV", "TWICE", "MEMORY", "SHARED", "DEEPER" }), "global chips from elsewhere become the project's own");
			Assert.That(Inverters("Full", "SHARED"), Is.EqualTo(4));
			Assert.That(Loader.LoadAllGlobalChipDescriptions(), Is.Empty);
			Assert.That(File.ReadAllText(Program("Full", "game.v2.hex")), Is.EqualTo("1 2 3"));
			Assert.That(File.Exists(Program("Full", "private.txt")), Is.False);
			Assert.That(Loader.LoadChipTests("Full", "INV").Outputs[0][0], Is.EqualTo(1u));
			Assert.That(Directory.GetDirectories(Path.Combine(SavePaths.AllData, "Cloud Staging")), Is.Empty);
		}

		[Test]
		public void SameGlobalChipStaysGlobal()
		{
			SaveFullProject("Full");
			ProjectBundle bundle = ProjectBundle.FromProject("Full");
			string copy = bundle.SaveAsNew("Full");
			Assert.That(copy, Is.EqualTo("Full (2)"));
			Assert.That(Loader.LoadProjectDescription(copy).AllCustomChipNames, Has.Length.EqualTo(3));
		}

		[Test]
		public void BundledExamplesSurviveTheTrip()
		{
			string examples = Path.Combine(Application.dataPath, "Resources", "BundledProjects");
			string[] names = Directory.GetDirectories(examples).Select(Path.GetFileName).ToArray();
			Assert.That(names, Is.Not.Empty);
			foreach (string name in names)
			{
				SaveUtils.CopyDirectory(Path.Combine(examples, name), SavePaths.GetProjectPath(name), true);
				ProjectBundle bundle = ProjectBundle.FromProject(name).Checked();
				string copy = ProjectBundle.Parse(bundle.ToJson()).SaveAsNew(name);
				Assert.That(ProjectBundle.FromProject(copy).Fingerprint(), Is.EqualTo(bundle.Fingerprint()), name);
				Assert.That(bundle.Chips, Is.Not.Empty, name);
			}
		}

		[Test]
		public void FingerprintNoticesOnlyWhatThePlayerChanged()
		{
			SaveProject("P", Chip("INV"));
			string before = ProjectBundle.FromProject("P").Fingerprint();

			ProjectDescription project = Loader.LoadProjectDescription("P");
			project.Prefs_SimPaused = !project.Prefs_SimPaused;
			project.Prefs_SimTargetStepsPerSecond += 100; // the speed shared by all projects
			project.ChipCollections[0].IsToggledOpen = true;
			project.CreationTime = project.CreationTime.AddDays(1);
			Saver.SaveProjectDescription(project);
			Assert.That(ProjectBundle.FromProject("P").Fingerprint(), Is.EqualTo(before));

			project.ChipCollections[0].Name = "OURS";
			Saver.SaveProjectDescription(project);
			string renamed = ProjectBundle.FromProject("P").Fingerprint();
			Assert.That(renamed, Is.Not.EqualTo(before));

			Saver.SaveChip(Chip("INV", 2), "P");
			Assert.That(ProjectBundle.FromProject("P").Fingerprint(), Is.Not.EqualTo(renamed));
		}

		[Test]
		public void TextThatLooksLikeADateStaysAsItIs()
		{
			ChipDescription chip = Chip("INV");
			chip.SubChips[0].Label = "2026-12-21T10:00:00Z";
			SaveProject("P", chip);
			ProjectBundle bundle = ProjectBundle.Parse(ProjectBundle.FromProject("P").ToJson());
			Assert.That(bundle.Chips[0].SubChips[0].Label, Is.EqualTo("2026-12-21T10:00:00Z"));
		}

		static JObject Good()
		{
			SaveProject("Good", Chip("INV"), Chip("TWICE", 1, "INV"));
			return JObject.Parse(ProjectBundle.FromProject("Good").ToJson());
		}

		static IEnumerable<TestCaseData> Bad()
		{
			yield return Case("no format", j => j.Remove("Format"));
			yield return Case("no project", j => j.Remove("Project"));
			yield return Case("chip list too long", j => ((JArray)j["Project"]["AllCustomChipNames"]).Add("GHOST"));
			yield return Case("chip list too short", j => ((JArray)j["Project"]["AllCustomChipNames"]).RemoveAt(0));
			yield return Case("chip name leaves the folder", j => Rename(j, "../../evil"));
			yield return Case("chip name leaves the folder on Windows", j => Rename(j, "..\\evil"));
			yield return Case("chip name is a device", j => Rename(j, "CON"));
			yield return Case("chip name has a line break", j => Rename(j, "A\nB"));
			yield return Case("two chips of one name", j => Rename(j, "twice"));
			yield return Case("chip pretends to be built in", j => j["Chips"][0]["ChipType"] = 1);
			yield return Case("chip contains itself", j => j["Chips"][0]["SubChips"][0]["Name"] = "TWICE");
			yield return Case("pin of three bits", j => j["Chips"][0]["InputPins"][0]["BitCount"] = 3);
			yield return Case("wire joins a wire that is not there", j =>
			{
				j["Chips"][0]["Wires"][0]["ConnectionType"] = 1;
				j["Chips"][0]["Wires"][0]["ConnectedWireIndex"] = 99;
			});
			yield return Case("two parts with one id", j => j["Chips"][0]["SubChips"][0]["ID"] = j["Chips"][0]["InputPins"][0]["ID"]);
			yield return Case("huge part data", j => j["Chips"][0]["SubChips"][0]["InternalData"] = new JArray(Enumerable.Range(0, 257)));
			yield return Case("program leaves the folder", j => AddProgram(j, "../evil.hex"));
			yield return Case("program that could run", j => AddProgram(j, "evil.exe"));
			yield return Case("program with a hidden name", j => AddProgram(j, ".evil.txt"));
			yield return Case("program not in base64", j => j["Programs"] = new JArray(new JObject { { "Name", "a.hex" }, { "Data", "?" } }));
			yield return Case("chips are not a list of chips", j => j["Chips"] = new JArray(1, 2));
			yield return Case("tests outside the folder", j => j["Tests"] = new JArray(new JObject { { "ChipName", "../x" } }));

			static TestCaseData Case(string name, Action<JObject> spoil) => new TestCaseData(spoil).SetName("Refuses: " + name);

			static void Rename(JObject j, string name)
			{
				j["Chips"][0]["Name"] = name;
				j["Project"]["AllCustomChipNames"][0] = name;
				j["Chips"][1]["SubChips"] = new JArray();
			}

			static void AddProgram(JObject j, string name) => j["Programs"] = new JArray(new JObject { { "Name", name }, { "Data", "MQ==" } });
		}

		[TestCaseSource(nameof(Bad))]
		public void RefusesBadBundles(Action<JObject> spoil)
		{
			JObject json = Good();
			Assert.DoesNotThrow(() => ProjectBundle.Parse(json.ToString()));
			spoil(json);
			InvalidDataException e = Assert.Throws<InvalidDataException>(() => ProjectBundle.Parse(json.ToString()));
			Assert.That(e.Message, Is.EqualTo("This project is damaged and can't be opened."));
		}

		[TestCase("")]
		[TestCase("[]")]
		[TestCase("null")]
		[TestCase("{\"Format\":1")]
		[TestCase("<html>")]
		public void RefusesWhatIsNoBundle(string text) => Assert.Throws<InvalidDataException>(() => ProjectBundle.Parse(text));

		[Test]
		public void TellsWhenANewerVersionIsNeeded()
		{
			JObject json = Good();
			json["Chips"][0]["SubChips"][0]["Name"] = "QUANTUM GATE";
			Assert.That(Assert.Throws<InvalidDataException>(() => ProjectBundle.Parse(json.ToString())).Message, Does.Contain("newer version"));

			json = Good();
			json["Format"] = 2;
			Assert.That(Assert.Throws<InvalidDataException>(() => ProjectBundle.Parse(json.ToString())).Message, Does.Contain("newer version"));
		}

		[Test]
		public void RefusesAChipThatWouldFillTheMemory()
		{
			List<ChipDescription> chips = new() { Chip("L0") };
			for (int level = 1; level <= 10; level++) chips.Add(Chip("L" + level, 1, Enumerable.Repeat("L" + (level - 1), 10).ToArray()));
			SaveProject("Bomb", chips.ToArray());
			Assert.Throws<InvalidDataException>(() => ProjectBundle.Parse(ProjectBundle.FromProject("Bomb").ToJson()));
		}

		[TestCase("Snake", "Snake")]
		[TestCase("a/b:c", "abc")]
		[TestCase("..", "Project")]
		[TestCase("CON", "Project")]
		[TestCase(null, "Project")]
		[TestCase("A very long name of a project", "A very long name of")]
		public void ProjectNamesFromElsewhereAreCleaned(string name, string cleaned) => Assert.That(ProjectBundle.CleanProjectName(name), Is.EqualTo(cleaned));

		[Test]
		public void TakenNamesGetANumberOrAWord()
		{
			SaveProject("Twenty letters long!", Chip("INV"));
			ProjectBundle bundle = ProjectBundle.FromProject("Twenty letters long!");
			Assert.That(bundle.SaveAsNew("twenty letters LONG!"), Is.EqualTo("twenty letters L (2)"));
			Assert.That(bundle.SaveAsNew("Twenty letters long!", "cloud"), Is.EqualTo("Twenty lette (cloud)"));
			Assert.That(bundle.SaveAsNew("Twenty letters long!", "cloud"), Is.EqualTo("Twenty let (cloud 2)"));
		}

		[Test]
		public void ReplaceKeepsWhatOnlyThisComputerHas()
		{
			SaveFullProject("Full");
			ProjectBundle bundle = ProjectBundle.FromProject("Full");
			Saver.DeleteChip("INV", "Full");
			Directory.CreateDirectory(SavePaths.GetExportsPath("Full"));
			File.WriteAllText(Path.Combine(SavePaths.GetExportsPath("Full"), "out.v"), "module");

			bundle.Replace("Full", null);
			Assert.That(Inverters("Full"), Is.EqualTo(1));
			Assert.That(File.ReadAllText(Program("Full", "private.txt")), Is.EqualTo("my notes"));
			Assert.That(File.Exists(Path.Combine(SavePaths.GetExportsPath("Full"), "out.v")));
			Assert.That(Directory.GetFiles(SavePaths.GetDeletedChipsPath("Full")), Has.Length.EqualTo(1));
			Assert.That(Projects(), Is.EqualTo(new[] { "Full" }));
		}

		[Test]
		public void InterruptedReplaceLosesNothing()
		{
			SaveProject("P", Chip("INV"));
			string staging = Path.Combine(SavePaths.AllData, "Cloud Staging");
			Directory.CreateDirectory(Path.Combine(staging, "new half"));
			Directory.Move(SavePaths.GetProjectPath("P"), Path.Combine(staging, "old P"));

			ProjectBundle.CleanStaging();
			Assert.That(Directory.GetDirectories(staging), Is.Empty);
			Assert.That(File.Exists(Path.Combine(SavePaths.GetDeletedProjectPath("P"), SavePaths.ProjectFileName)));
		}
	}

	// The same rules as the real server, in memory.
	class FakeCloud : ICloudTransport
	{
		class Project
		{
			public string Name;
			public int Revision;
			public bool Deleted;
			public JObject Bundle;
		}

		readonly Dictionary<string, Project> projects = new();
		public readonly List<string> Log = new();
		public int FailWith = -1;
		public string RefuseWith;
		public Action Meanwhile; // something that happens just before the next answer
		public string MeanwhileOn = "";

		public void Send(string method, string path, string body, Action<CloudResponse> done)
		{
			Log.Add(method + " " + path.Split('/')[0]);
			if (Meanwhile != null && method == MeanwhileOn)
			{
				Action happens = Meanwhile;
				Meanwhile = null;
				happens();
			}

			done(FailWith >= 0 ? new CloudResponse { Status = FailWith } : Answer(method, path, body == null ? null : JObject.Parse(body)));
		}

		CloudResponse Answer(string method, string path, JObject body)
		{
			if (path == "projects")
			{
				return new CloudResponse
				{
					Status = 200,
					Json = new JObject { { "projects", new JArray(projects.Select(p => new JObject { { "id", p.Key }, { "name", p.Value.Name }, { "rev", p.Value.Revision }, { "deleted", p.Value.Deleted } })) } }
				};
			}

			string id = path.Substring("projects/".Length);
			projects.TryGetValue(id, out Project project);
			switch (method)
			{
				case "GET":
					return project == null ? Error(404, "not_found") : new CloudResponse { Status = 200, Json = new JObject { { "rev", project.Revision }, { "name", project.Name }, { "bundle", project.Bundle.DeepClone() } } };
				case "DELETE":
					if (project == null) return Error(404, "not_found");
					project.Deleted = true;
					return new CloudResponse { Status = 200, Json = new JObject { { "ok", true } } };
				default:
					if (RefuseWith != null) return Error(400, RefuseWith);
					if (project != null && (int)body["base_rev"] != project.Revision) return Error(409, "conflict");
					project ??= projects[id] = new Project();
					project.Name = (string)body["name"];
					project.Revision++;
					project.Deleted = false;
					project.Bundle = (JObject)body["bundle"];
					return new CloudResponse { Status = 200, Json = new JObject { { "rev", project.Revision } } };
			}
		}

		static CloudResponse Error(int status, string error) => new() { Status = status, Json = new JObject { { "error", error } } };
		public void Forget() => projects.Clear();
	}

	// The real server, when SANDWIRED_CLOUD_TEST holds its address (see the server's README).
	class RealCloud : ICloudTransport
	{
		static readonly HttpClient http = new();
		readonly string address;
		readonly string visitor = $"10.{new System.Random().Next(255)}.{new System.Random().Next(255)}.{new System.Random().Next(255)}";
		public string Token;

		public RealCloud(string address) => this.address = address;

		public void Send(string method, string path, string body, Action<CloudResponse> done)
		{
			HttpRequestMessage request = new(new HttpMethod(method), address + path);
			request.Headers.Add("X-Real-IP", visitor);
			if (Token != null) request.Headers.Add("Authorization", "Bearer " + Token);
			if (body != null) request.Content = new StringContent(body, Encoding.UTF8, "application/json");
			HttpResponseMessage response = http.Send(request);
			done(CloudResponse.Read((int)response.StatusCode, response.Content.ReadAsStringAsync().Result));
		}
	}

	[TestFixture(false)]
	[TestFixture(true)]
	public class CloudSyncTests : CloudTestBase
	{
		readonly bool real;
		ICloudTransport cloud;
		CloudSync sync;
		string open;
		string nick;
		int changes;

		public CloudSyncTests(bool real) => this.real = real;
		FakeCloud Fake => cloud as FakeCloud;

		[SetUp]
		public void SignInOnBothComputers()
		{
			open = null;
			changes = 0;
			string token = "token";
			nick = "Tester" + Guid.NewGuid().ToString("N").Substring(0, 10);
			if (real)
			{
				string address = Environment.GetEnvironmentVariable("SANDWIRED_CLOUD_TEST");
				if (string.IsNullOrEmpty(address)) Assert.Ignore("SANDWIRED_CLOUD_TEST is not set.");
				RealCloud server = new(address);
				server.Send("POST", "account", new JObject { { "nick", nick }, { "password", "correct horse" } }.ToString(), r => token = (string)r.Json["token"]);
				server.Token = token;
				cloud = server;
			}
			else cloud = new FakeCloud();

			foreach (string name in new[] { "B", "A" })
			{
				SwitchTo(name);
				CloudAccount.Active.Nick = nick;
				CloudAccount.Active.Token = token;
				CloudAccount.Active.Save();
			}

			sync = new CloudSync(cloud) { OpenProject = () => open };
			sync.ProjectsChanged += () => changes++;
		}

		void Sync(CloudSync.State expected = CloudSync.State.Idle)
		{
			changes = 0;
			sync.Start();
			DateTime limit = DateTime.Now.AddSeconds(20);
			while (sync.Busy)
			{
				sync.Update();
				Assert.That(DateTime.Now, Is.LessThan(limit), "the sync never ended");
			}

			Assert.That(sync.Current, Is.EqualTo(expected), sync.Error);
		}

		static void PutInCloud(string name) => CloudLink.New(CloudAccount.Active.Key).Save(name);

		// The same project on both computers, saved in the cloud.
		void Share(string name = "P")
		{
			SaveProject(name, Chip("INV"));
			PutInCloud(name);
			Sync();
			SwitchTo("B");
			Sync();
			SwitchTo("A");
		}

		[Test]
		public void ProjectAppearsOnTheOtherComputer()
		{
			SaveProject("P", Chip("INV", 3));
			SaveProject("Mine only", Chip("INV"));
			PutInCloud("P");
			Sync();
			Assert.That(changes, Is.Zero);
			Assert.That(sync.ProjectErrors, Is.Empty);

			SwitchTo("B");
			Sync();
			Assert.That(Projects(), Is.EqualTo(new[] { "P" }));
			Assert.That(Inverters("P"), Is.EqualTo(3));
			Assert.That(changes, Is.EqualTo(1));
		}

		[Test]
		public void ChangesGoBothWays()
		{
			Share();
			Saver.SaveChip(Chip("INV", 2), "P");
			Sync();
			SwitchTo("B");
			Sync();
			Assert.That(Inverters("P"), Is.EqualTo(2));
			Saver.SaveChip(Chip("INV", 3), "P");
			Sync();
			SwitchTo("A");
			Sync();
			Assert.That(Inverters("P"), Is.EqualTo(3));
			Assert.That(Projects(), Is.EqualTo(new[] { "P" }));
		}

		[Test]
		public void NothingIsSentWhenNothingChanged()
		{
			if (real) Assert.Ignore("counts requests");
			Share();
			Fake.Log.Clear();
			Sync();
			SwitchTo("B");
			Sync();
			Assert.That(Fake.Log, Is.EqualTo(new[] { "GET projects", "GET projects" }));
		}

		[Test]
		public void ChangedInTwoPlacesKeepsBoth()
		{
			Share();
			Saver.SaveChip(Chip("INV", 2), "P");
			Sync();
			SwitchTo("B");
			Saver.SaveChip(Chip("INV", 3), "P");
			Sync();
			Assert.That(Projects(), Is.EqualTo(new[] { "P", "P (cloud)" }));
			Assert.That(Inverters("P"), Is.EqualTo(3));
			Assert.That(Inverters("P (cloud)"), Is.EqualTo(2));

			SwitchTo("A");
			Sync();
			Assert.That(Projects(), Is.EqualTo(new[] { "P", "P (cloud)" }));
			Assert.That(Inverters("P"), Is.EqualTo(3));
			Assert.That(Inverters("P (cloud)"), Is.EqualTo(2));
			Sync();
			SwitchTo("B");
			Sync();
			Assert.That(Projects(), Has.Length.EqualTo(2), "and it stays at that");
		}

		[Test]
		public void SameChangeInTwoPlacesIsNoConflict()
		{
			Share();
			Saver.SaveChip(Chip("INV", 2), "P");
			Sync();
			SwitchTo("B");
			Saver.SaveChip(Chip("INV", 2), "P");
			Sync();
			Assert.That(Projects(), Is.EqualTo(new[] { "P" }));
		}

		[Test]
		public void OpenProjectIsNotReplaced()
		{
			Share();
			Saver.SaveChip(Chip("INV", 2), "P");
			Sync();
			SwitchTo("B");
			open = "P";
			Sync();
			Assert.That(Inverters("P"), Is.EqualTo(1));
			open = null;
			Sync();
			Assert.That(Inverters("P"), Is.EqualTo(2));
		}

		[Test]
		public void DeletedHereStaysInTheCloudAndElsewhere()
		{
			if (!real) Fake.Log.Clear();
			Share();
			Saver.DeleteProject("P");
			Sync();
			Assert.That(Projects(), Is.Empty);
			Assert.That(CloudAccount.Active.DeletedProjects, Has.Length.EqualTo(1), "remembered so it is not downloaded again here");
			if (!real) Assert.That(Fake.Log, Has.None.StartsWith("DELETE"), "deleting here does not touch the cloud");

			SwitchTo("B");
			Sync();
			Assert.That(Projects(), Is.EqualTo(new[] { "P" }));
			Assert.That(CloudLink.Load("P"), Is.Not.Null, "still kept in the cloud");
			Sync();
			SwitchTo("A");
			Sync();
			Assert.That(Projects(), Is.Empty);
		}

		[Test]
		public void DeletedHereDoesNotComeBackWhenChangedElsewhere()
		{
			Share();
			Saver.DeleteProject("P");
			Sync();
			SwitchTo("B");
			Saver.SaveChip(Chip("INV", 2), "P");
			Sync();
			SwitchTo("A");
			Sync();
			Assert.That(Projects(), Is.Empty);

			SwitchTo("B");
			Sync();
			Assert.That(Inverters("P"), Is.EqualTo(2), "the cloud's copy is the one changed on B");
		}

		[Test]
		public void DeletedInTheCloudIsGoneEverywhereButStaysOnDisk()
		{
			if (real) Assert.Ignore("uses the fake cloud");
			Share();
			string id = CloudLink.Load("P").Id;
			Fake.Send("DELETE", "projects/" + id, null, response => Assert.That(response.Ok, Is.True));
			Sync();
			Assert.That(Projects(), Is.EqualTo(new[] { "P" }), "the copy on this computer stays");
			Assert.That(CloudLink.Load("P"), Is.Null, "and is no longer tied to the cloud");

			SwitchTo("B");
			Sync();
			Assert.That(Projects(), Is.EqualTo(new[] { "P" }));
			Assert.That(CloudLink.Load("P"), Is.Null);
		}

		[Test]
		public void DeletingWithoutInternetIsRemembered()
		{
			if (real) Assert.Ignore("needs a broken connection");
			Share();
			Saver.DeleteProject("P");
			Fake.FailWith = 0;
			Sync(CloudSync.State.Offline);
			CloudAccount.Reload();
			Assert.That(CloudAccount.Active.DeletedProjects, Has.Length.EqualTo(1));
			Fake.FailWith = -1;
			Sync();
			Assert.That(Projects(), Is.Empty);
		}

		[Test]
		public void RenameTravels()
		{
			Share();
			Saver.RenameProject("P", "Q");
			Sync();
			SwitchTo("B");
			Sync();
			Assert.That(Projects(), Is.EqualTo(new[] { "Q" }));
			Assert.That(Loader.LoadProjectDescription("Q").ProjectName, Is.EqualTo("Q"));
		}

		[Test]
		public void AnotherProjectOfTheSameNameIsLeftAlone()
		{
			SwitchTo("B");
			SaveProject("P", Chip("INV", 5));
			SwitchTo("A");
			SaveProject("P", Chip("INV"));
			PutInCloud("P");
			Sync();

			SwitchTo("B");
			Sync();
			Assert.That(Projects(), Is.EqualTo(new[] { "P", "P (cloud)" }));
			Assert.That(Inverters("P"), Is.EqualTo(5));

			// Its name here is no renaming: the cloud keeps the first one.
			Saver.SaveChip(Chip("INV", 2), "P (cloud)");
			Sync();
			SwitchTo("A");
			Sync();
			Assert.That(Projects(), Is.EqualTo(new[] { "P" }));
			Assert.That(Inverters("P"), Is.EqualTo(2));
		}

		[Test]
		public void CopyOfAProjectIsAProjectOfItsOwn()
		{
			Share();
			Saver.DuplicateProject("P", "P copy");
			Assert.That(CloudLink.Load("P copy"), Is.Null);
			SaveUtils.CopyDirectory(SavePaths.GetProjectPath("P"), SavePaths.GetProjectPath("Z by hand"), true);
			Saver.SaveChip(Chip("INV", 4), "Z by hand");
			Sync();
			Assert.That(CloudLink.Load("Z by hand"), Is.Null);
			SwitchTo("B");
			Sync();
			Assert.That(Projects(), Is.EqualTo(new[] { "P" }));
			Assert.That(Inverters("P"), Is.EqualTo(1));
		}

		[Test]
		public void GlobalChipsTravelInsideTheProject()
		{
			SaveProject("P", Chip("TOP", 1, "SHARED"));
			Saver.SaveGlobalChip(Chip("SHARED", 2));
			PutInCloud("P");
			Sync();
			SwitchTo("B");
			Sync();
			Assert.That(Inverters("P", "SHARED"), Is.EqualTo(2));
			Sync();
			SwitchTo("A");
			Saver.SaveGlobalChip(Chip("SHARED", 3));
			Sync();
			SwitchTo("B");
			Sync();
			Assert.That(Inverters("P", "SHARED"), Is.EqualTo(3));
		}

		[Test]
		public void AnotherAccountDoesNotTouchTheProject()
		{
			if (real) Assert.Ignore("needs a second account");
			Share();
			CloudAccount.Active.Nick = "Somebody";
			CloudAccount.Active.Save();
			Fake.Forget();
			Sync();
			Assert.That(CloudLink.Load("P"), Is.Not.Null);
			Assert.That(Fake.Log.Last(), Is.EqualTo("GET projects"));
		}

		[Test]
		public void DamagedProjectIsNotSent()
		{
			Share();
			foreach (string file in Directory.GetFiles(SavePaths.GetChipsPath("P"))) File.WriteAllText(file, "{");
			Sync();
			Assert.That(sync.ProjectErrors.Keys, Is.EqualTo(new[] { "P" }));
			SwitchTo("B");
			Sync();
			Assert.That(Inverters("P"), Is.EqualTo(1));
		}

		[TestCase(0, CloudSync.State.Offline)]
		[TestCase(503, CloudSync.State.Offline)]
		[TestCase(429, CloudSync.State.Offline)]
		[TestCase(401, CloudSync.State.Failed)]
		public void TroubleLeavesProjectsAlone(int status, CloudSync.State state)
		{
			if (real) Assert.Ignore("needs a broken server");
			SaveProject("P", Chip("INV"));
			PutInCloud("P");
			Fake.FailWith = status;
			Sync(state);
			Assert.That(sync.Error, Is.Not.Empty);
			Assert.That(CloudAccount.Active.SignedIn, Is.EqualTo(status != 401));
			Assert.That(Inverters("P"), Is.EqualTo(1));
		}

		[Test]
		public void RefusedProjectIsReportedAndOthersGoOn()
		{
			if (real) Assert.Ignore("needs a full cloud");
			SaveProject("P", Chip("INV"));
			PutInCloud("P");
			Fake.RefuseWith = "no_room";
			Sync();
			Assert.That(sync.ProjectErrors["P"], Does.Contain("no room"));
			Fake.RefuseWith = null;
			Sync();
			Assert.That(sync.ProjectErrors, Is.Empty);
		}

		[Test]
		public void ChangedWhileTheNewVersionWasOnItsWay()
		{
			if (real) Assert.Ignore("needs exact timing");
			Share();
			Saver.SaveChip(Chip("INV", 2), "P");
			Sync();
			SwitchTo("B");
			// The answer to the list, then to the download.
			Fake.MeanwhileOn = "GET";
			Fake.Meanwhile = () => Fake.Meanwhile = () => Saver.SaveChip(Chip("INV", 3), "P");
			Sync();
			Assert.That(Projects(), Is.EqualTo(new[] { "P", "P (cloud)" }));
			Assert.That(Inverters("P"), Is.EqualTo(3));
			Assert.That(Inverters("P (cloud)"), Is.EqualTo(2));
		}

		[Test]
		public void DeletedWhileItWasBeingSent()
		{
			if (real) Assert.Ignore("needs exact timing");
			SaveProject("P", Chip("INV"));
			PutInCloud("P");
			Fake.MeanwhileOn = "PUT";
			Fake.Meanwhile = () => Saver.DeleteProject("P");
			Sync();
			Assert.That(Projects(), Is.Empty);
		}
	}

	public class CloudAccountTests : CloudTestBase
	{
		[TestCase("https://nea.ovh/api/sandwired/", true)]
		[TestCase("http://127.0.0.1:8793/v1/", true)]
		[TestCase("http://localhost:8793/v1/", true)]
		[TestCase("http://nea.ovh/api/sandwired/", false)]
		[TestCase("https://nea.ovh", false)]
		[TestCase("file:///etc/", false)]
		[TestCase("", false)]
		[TestCase(null, false)]
		public void OnlyEncryptedServers(string server, bool valid) => Assert.That(CloudAccount.ValidServer(server), Is.EqualTo(valid));

		[Test]
		public void SurvivesARestartAndADamagedFile()
		{
			CloudAccount.Active.Nick = "Ada";
			CloudAccount.Active.Token = "t";
			CloudAccount.Active.Save();
			CloudAccount.Reload();
			Assert.That(CloudAccount.Active.SignedIn);
			Assert.That(CloudAccount.Active.Nick, Is.EqualTo("Ada"));

			File.WriteAllText(Path.Combine(SavePaths.AllData, "Cloud.json"), "{");
			CloudAccount.Reload();
			Assert.That(CloudAccount.Active.SignedIn, Is.False);
			Assert.That(CloudAccount.Active.Server, Is.EqualTo(CloudAccount.DefaultServer));
		}

		[TestCase("ABCD-EFGH", "ABCD-EFGH")]
		[TestCase("  abcdefgh ", "ABCD-EFGH")]
		[TestCase("abcd efgh", "ABCD-EFGH")]
		[TestCase("https://nea.ovh/sandwired/p/?k=ABCD-EFGH", "ABCD-EFGH")]
		[TestCase("https://example.org/play/?lang=pl&p=abcd-2345#x", "ABCD-2345")]
		[TestCase("https://nea.ovh/sandwired/p/", null)]
		[TestCase("https://nea.ovh/ABCDEFGH", null)]
		[TestCase("ABCD-EFG", null)]
		[TestCase("ABCD-EFGHJ", null)]
		[TestCase("ABCD-EFG0", null)] // 0, 1, I and O are not used
		[TestCase("https://nea.ovh/?k=ABCD-EFGH/../../me", null)]
		[TestCase("", null)]
		[TestCase(null, null)]
		public void ShareCodesAreFoundInWhatPeoplePaste(string text, string code) => Assert.That(ShareCode.Find(text), Is.EqualTo(code));

		// A label that looks like a date comes out as it went in.
		[Test]
		public void AnswersAreReadAsTheyAre()
		{
			CloudResponse response = CloudResponse.Read(200, "{\"title\":\"2026-12-21T10:00:00Z\"}");
			Assert.That(response.Ok);
			Assert.That((string)response.Json["title"], Is.EqualTo("2026-12-21T10:00:00Z"));
			Assert.That(CloudResponse.Read(200, "<html>Sign in to the hotel</html>").Ok, Is.False);
			Assert.That(CloudSync.Explain(CloudResponse.Read(404, "<html></html>")), Does.StartWith("Can't reach the cloud."));
		}

		// A project that happens to be called like a code is not looked for in the page's address.
		[TestCase("https://example.org/play/?p=ABCD-EFGH", "ABCD-EFGH")]
		[TestCase("ABCD-EFGH", null)]
		public void OnlyTheAddressOfAShareHasACode(string address, string code) => Assert.That(ShareCode.InAddress(address), Is.EqualTo(code));
	}
}
