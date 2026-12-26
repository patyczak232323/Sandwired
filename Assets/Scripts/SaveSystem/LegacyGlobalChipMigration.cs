using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using DLS.Description;
using DLS.Game;
using UnityEngine;

namespace DLS.SaveSystem
{
        // Older versions could share chips between every project ("global" chips). Projects now keep
        // their chips to themselves, so on startup the ones a project still uses are copied into it.
        public static class LegacyGlobalChipMigration
        {
                public static string GlobalChipsPath => Path.Combine(SavePaths.AllData, "Global Chips");

                public static void MigrateAll()
                {
                        if (!Directory.Exists(GlobalChipsPath) || !Directory.Exists(SavePaths.ProjectsPath)) return;

                        Dictionary<string, ChipDescription> globalChips = LoadGlobalChips();
                        if (globalChips.Count == 0) return;

                        HashSet<string> builtinNames = new(BuiltinChipCreator.CreateAllBuiltinChipDescriptions().Select(c => c.Name), ChipDescription.NameComparer);
                        foreach (string directory in Directory.EnumerateDirectories(SavePaths.ProjectsPath).OrderBy(path => path, StringComparer.Ordinal))
                        {
                                string projectName = Path.GetFileName(directory);
                                try
                                {
                                        MigrateProject(projectName, globalChips, builtinNames);
                                }
                                catch (Exception e)
                                {
                                        Debug.LogWarning($"Could not move shared chips into project '{projectName}': {e.Message}");
                                }
                        }
                }

                static Dictionary<string, ChipDescription> LoadGlobalChips()
                {
                        Dictionary<string, ChipDescription> chips = new(ChipDescription.NameComparer);
                        foreach (string path in Directory.EnumerateFiles(GlobalChipsPath, "*.json").OrderBy(p => p, StringComparer.OrdinalIgnoreCase))
                        {
                                try
                                {
                                        ChipDescription chip = Serializer.DeserializeChipDescription(File.ReadAllText(path));
                                        if (chip == null || string.IsNullOrWhiteSpace(chip.Name)) continue;
                                        chips[chip.Name] = Loader.NormalizeChipDescription(chip, path);
                                }
                                catch (Exception e)
                                {
                                        Debug.LogWarning($"Could not read old shared chip '{path}': {e.Message}");
                                }
                        }

                        return chips;
                }

                static void MigrateProject(string projectName, Dictionary<string, ChipDescription> globalChips, HashSet<string> builtinNames)
                {
                        ProjectDescription description = Loader.LoadProjectDescription(projectName);
                        Dictionary<string, ChipDescription> localChips = new(ChipDescription.NameComparer);
                        foreach (string name in description.AllCustomChipNames ?? Array.Empty<string>())
                        {
                                try
                                {
                                        localChips[name] = Loader.LoadProjectChipDescription(projectName, name);
                                }
                                catch (Exception)
                                {
                                        // A damaged chip is reported when the project is opened; leave it alone here.
                                }
                        }

                        Queue<string> toVisit = new();
                        foreach (ChipDescription chip in localChips.Values)
                        {
                                foreach (SubChipDescription subChip in chip.SubChips ?? Array.Empty<SubChipDescription>())
                                {
                                        if (UsesGlobal(subChip.Name, localChips, globalChips, builtinNames)) toVisit.Enqueue(subChip.Name);
                                }
                        }

                        if (UsesGlobal(description.StartupChipName, localChips, globalChips, builtinNames)) toVisit.Enqueue(description.StartupChipName);
                        foreach (StarredItem item in description.StarredList ?? new List<StarredItem>())
                        {
                                if (!item.IsCollection && UsesGlobal(item.Name, localChips, globalChips, builtinNames)) toVisit.Enqueue(item.Name);
                        }

                        foreach (ChipCollection collection in description.ChipCollections ?? new List<ChipCollection>())
                        {
                                foreach (string name in collection.Chips ?? new List<string>())
                                {
                                        if (UsesGlobal(name, localChips, globalChips, builtinNames)) toVisit.Enqueue(name);
                                }
                        }

                        List<string> added = new();
                        while (toVisit.Count > 0)
                        {
                                string name = toVisit.Dequeue();
                                if (!UsesGlobal(name, localChips, globalChips, builtinNames)) continue;

                                ChipDescription chip = globalChips[name];
                                localChips[chip.Name] = chip;
                                added.Add(chip.Name);
                                Saver.SaveChip(chip, projectName);

                                foreach (SubChipDescription subChip in chip.SubChips ?? Array.Empty<SubChipDescription>())
                                {
                                        if (UsesGlobal(subChip.Name, localChips, globalChips, builtinNames)) toVisit.Enqueue(subChip.Name);
                                }
                        }

                        if (added.Count == 0) return;
                        description.AllCustomChipNames = (description.AllCustomChipNames ?? Array.Empty<string>()).Concat(added).ToArray();
                        Saver.SaveProjectDescription(description, updateSaveTime: false);
                }

                static bool UsesGlobal(string name, Dictionary<string, ChipDescription> localChips, Dictionary<string, ChipDescription> globalChips, HashSet<string> builtinNames)
                {
                        return !string.IsNullOrWhiteSpace(name) &&
                               !localChips.ContainsKey(name) &&
                               !builtinNames.Contains(name) &&
                               globalChips.ContainsKey(name);
                }
        }
}
