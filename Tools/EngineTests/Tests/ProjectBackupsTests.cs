using System;
using System.IO;
using System.Linq;
using DLS.Description;
using DLS.Game;
using DLS.SaveSystem;
using NUnit.Framework;
using static DLS.Tests.ChipBuilder;

namespace DLS.Tests
{
        public class ProjectBackupsTests
        {
                string projectName;

                [SetUp]
                public void SetUp() => projectName = "SandwiredBackupTest_" + Guid.NewGuid().ToString("N").Substring(0, 10);

                [TearDown]
                public void TearDown()
                {
                        string path = SavePaths.GetProjectPath(projectName);
                        if (Directory.Exists(path)) Directory.Delete(path, true);
                        ProjectBackups.DeleteProject(projectName);
                }

                static ChipDescription Chip(string name, int extraInputs = 0)
                {
                        ChipBuilder b = new(name);
                        PinAddress a = b.Input("A");
                        for (int i = 0; i < extraInputs; i++) b.Input("X" + i);
                        b.Wire(NandOutput(b.Nand(a, a)), b.Output("Y"));
                        ChipDescription d = b.Build();
                        d.DLSVersion = "2.1.6";
                        return d;
                }

                void SaveProjectWithChip(string chipName, int extraInputs = 0)
                {
                        Saver.SaveProjectDescription(new ProjectDescription
                        {
                                ProjectName = projectName,
                                AllCustomChipNames = new[] { chipName }
                        });
                        Saver.SaveChip(Chip(chipName, extraInputs), projectName);
                }

                [Test]
                public void BackupKeepsAProjectAndRestoreBringsItBack()
                {
                        SaveProjectWithChip("INV");
                        Assert.IsTrue(ProjectBackups.BackupIfChanged(projectName, new DateTime(2026, 1, 2, 3, 4, 5)));
                        Assert.IsFalse(ProjectBackups.BackupIfChanged(projectName, new DateTime(2026, 1, 2, 3, 6, 5)), "an unchanged project is not copied again");

                        ProjectBackupInfo[] backups = ProjectBackups.List(projectName);
                        Assert.AreEqual(1, backups.Length);
                        Assert.AreEqual("20260102-030405", backups[0].Name);
                        Assert.AreEqual(new DateTime(2026, 1, 2, 3, 4, 5), backups[0].Time);

                        SaveProjectWithChip("INV", extraInputs: 2);
                        Assert.IsTrue(ProjectBackups.BackupIfChanged(projectName, new DateTime(2026, 1, 2, 3, 15, 0)));
                        Assert.AreEqual(3, Loader.LoadProjectChipDescription(projectName, "INV").InputPins.Length);

                        Assert.IsTrue(ProjectBackups.Restore(projectName, "20260102-030405", out string error), error);
                        Assert.AreEqual(string.Empty, error);
                        Assert.AreEqual(1, Loader.LoadProjectChipDescription(projectName, "INV").InputPins.Length);

                        // The newer state is still available in the backups.
                        ProjectBackupInfo[] after = ProjectBackups.List(projectName);
                        Assert.IsTrue(after.Length >= 2);
                        ProjectBackups.Restore(projectName, after[0].Name, out _);
                        Assert.AreEqual(3, Loader.LoadProjectChipDescription(projectName, "INV").InputPins.Length);
                }

                [Test]
                public void OnlyTheNewestTenBackupsAreKept()
                {
                        SaveProjectWithChip("INV");
                        for (int i = 0; i < 12; i++)
                        {
                                Saver.SaveChip(Chip("INV", extraInputs: i), projectName);
                                Assert.IsTrue(ProjectBackups.BackupIfChanged(projectName, new DateTime(2026, 1, 1 + i, 12, 0, 0)));
                        }

                        ProjectBackupInfo[] backups = ProjectBackups.List(projectName);
                        Assert.AreEqual(ProjectBackups.MaxBackups, backups.Length);
                        Assert.AreEqual("20260112-120000", backups[0].Name);
                        Assert.AreEqual("20260103-120000", backups[backups.Length - 1].Name);
                }

                [Test]
                public void RestoreKeepsLocalExportsDeletedChipsAndCloudLink()
                {
                        SaveProjectWithChip("INV");
                        ProjectBackups.Backup(projectName, new DateTime(2026, 2, 1, 10, 0, 0));

                        string exports = Path.Combine(SavePaths.GetProjectPath(projectName), "Exports");
                        Directory.CreateDirectory(exports);
                        File.WriteAllText(Path.Combine(exports, "shot.txt"), "picture");
                        string deleted = SavePaths.GetDeletedChipsPath(projectName);
                        Directory.CreateDirectory(deleted);
                        File.WriteAllText(Path.Combine(deleted, "OLD.json"), "{}");
                        new CloudLink { Account = "ACC", Id = "LINK" }.Save(projectName);

                        SaveProjectWithChip("INV", extraInputs: 3);
                        Assert.IsTrue(ProjectBackups.Restore(projectName, "20260201-100000", out string error), error);
                        Assert.AreEqual(1, Loader.LoadProjectChipDescription(projectName, "INV").InputPins.Length);
                        Assert.AreEqual("picture", File.ReadAllText(Path.Combine(exports, "shot.txt")));
                        Assert.IsTrue(File.Exists(Path.Combine(deleted, "OLD.json")));
                        Assert.IsNotNull(CloudLink.Load(projectName));
                }

                [Test]
                public void RenameMovesBackupsAndDeleteRemovesThem()
                {
                        SaveProjectWithChip("INV");
                        ProjectBackups.Backup(projectName, new DateTime(2026, 3, 1, 8, 0, 0));
                        string renamed = projectName + "_renamed";
                        ProjectBackups.RenameProject(projectName, renamed);
                        try
                        {
                                Assert.IsEmpty(ProjectBackups.List(projectName));
                                Assert.AreEqual(1, ProjectBackups.List(renamed).Length);
                                ProjectBackups.DeleteProject(renamed);
                                Assert.IsEmpty(ProjectBackups.List(renamed));
                        }
                        finally
                        {
                                ProjectBackups.DeleteProject(renamed);
                        }
                }

                [Test]
                public void BackupsCannotEscapeTheirFolder()
                {
                        Assert.IsFalse(ProjectBackups.Restore(projectName, "../../Projects", out _));
                        Assert.IsEmpty(ProjectBackups.List(projectName));
                }

                [Test]
                public void SettingsDefaultToFifteenMinutesAndValidChoices()
                {
                        Assert.IsFalse(default(AppSettings).AutoBackupsDisabled, "backups are on by default");
                        Assert.AreEqual(15, AppSettings.Normalize(default(AppSettings)).BackupIntervalMinutes);
                        Assert.AreEqual(15, AppSettings.Normalize(new AppSettings { BackupIntervalMinutes = 7 }).BackupIntervalMinutes);
                        Assert.AreEqual(30, AppSettings.Normalize(new AppSettings { BackupIntervalMinutes = 30 }).BackupIntervalMinutes);
                        CollectionAssert.AreEqual(new[] { 5, 15, 30 }, new[] { 5, 15, 30 }.Where(AppSettings.IsValidBackupInterval));
                }
        }
}
