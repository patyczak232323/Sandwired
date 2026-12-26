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
        public class LegacyGlobalChipMigrationTests
        {
                string projectName;

                [SetUp]
                public void SetUp() => projectName = "SandwiredGlobalMigration_" + Guid.NewGuid().ToString("N").Substring(0, 10);

                [TearDown]
                public void TearDown()
                {
                        string path = SavePaths.GetProjectPath(projectName);
                        if (Directory.Exists(path)) Directory.Delete(path, true);
                        foreach (string name in new[] { "SharedGlobal", "Deeper" })
                        {
                                string file = Path.Combine(LegacyGlobalChipMigration.GlobalChipsPath, name + ".json");
                                if (File.Exists(file)) File.Delete(file);
                        }
                }

                static ChipDescription ChipWithSubchips(string name, params string[] subchips)
                {
                        ChipBuilder b = new(name);
                        foreach (string subchip in subchips) b.Chip(subchip);
                        ChipDescription chip = b.Build();
                        chip.DLSVersion = "2.1.6";
                        return chip;
                }

                [Test]
                public void ChipsStillUsedByAProjectAreCopiedIntoIt()
                {
                        string globalFolder = LegacyGlobalChipMigration.GlobalChipsPath;
                        Directory.CreateDirectory(globalFolder);
                        File.WriteAllText(Path.Combine(globalFolder, "SharedGlobal.json"), Serializer.SerializeChipDescription(ChipWithSubchips("SharedGlobal", "Deeper")));
                        File.WriteAllText(Path.Combine(globalFolder, "Deeper.json"), Serializer.SerializeChipDescription(ChipWithSubchips("Deeper")));

                        Saver.SaveProjectDescription(new ProjectDescription { ProjectName = projectName, AllCustomChipNames = new[] { "Root" } });
                        Saver.SaveChip(ChipWithSubchips("Root", "SharedGlobal"), projectName);

                        LegacyGlobalChipMigration.MigrateAll();

                        ProjectDescription migrated = Loader.LoadProjectDescription(projectName);
                        CollectionAssert.AreEquivalent(new[] { "Root", "SharedGlobal", "Deeper" }, migrated.AllCustomChipNames);
                        Assert.AreEqual(1, Loader.LoadProjectChipDescription(projectName, "SharedGlobal").SubChips.Length);
                        Assert.AreEqual("Deeper", Loader.LoadProjectChipDescription(projectName, "SharedGlobal").SubChips[0].Name);
                        Assert.IsNotNull(Loader.LoadProjectChipDescription(projectName, "Deeper"));
                }
        }
}
