using System.Collections.Generic;
using System.Linq;
using DLS.Description;

namespace DLS.Game
{
        public class ChipLibrary
        {
                public readonly List<ChipDescription> allChips = new();

                readonly HashSet<string> builtinChipNames = new(ChipDescription.NameComparer);
                readonly HashSet<string> localChipNames = new(ChipDescription.NameComparer);
                readonly Dictionary<string, ChipDescription> descriptionFromNameLookup = new(ChipDescription.NameComparer);

                readonly List<ChipDescription> hiddenChips = new();

                public ChipLibrary(ChipDescription[] localChips, ChipDescription[] builtinChips)
                {
                        // A project saved before a built-in chip existed may have a chip of its own with the
                        // same name. That chip keeps the name (its circuits refer to it), and the built-in
                        // is not offered in that project, rather than the project failing to open.
                        HashSet<string> userChipNames = new(ChipDescription.NameComparer);
                        foreach (ChipDescription chip in localChips) userChipNames.Add(chip.Name);

                        // Add built-in chips to list of all chips
                        foreach (ChipDescription chip in builtinChips)
                        {
                                if (userChipNames.Contains(chip.Name)) continue;

                                // Bus terminus chip should not be shown to the user (it is created automatically upon placement of a bus start point)
                                bool hidden = ChipTypeHelper.IsBusTerminusType(chip.ChipType);

                                AddChipToLibrary(chip, hidden);
                                builtinChipNames.Add(chip.Name);
                        }

                        foreach (ChipDescription chip in localChips)
                        {
                                AddChipToLibrary(chip);
                                localChipNames.Add(chip.Name);
                        }

                        RebuildChipDescriptionLookup();
                }

                void RebuildChipDescriptionLookup()
                {
                        descriptionFromNameLookup.Clear();
                        foreach (ChipDescription desc in allChips)
                        {
                                descriptionFromNameLookup.Add(desc.Name, desc);
                        }

                        foreach (ChipDescription desc in hiddenChips)
                        {
                                descriptionFromNameLookup.Add(desc.Name, desc);
                        }
                }


                public bool IsBuiltinChip(string name) => builtinChipNames.Contains(name);
                public bool IsLocalChip(string name) => localChipNames.Contains(name);

                public bool HasChip(string name) => TryGetChipDescription(name, out _);

                public ChipDescription GetChipDescription(string name) => descriptionFromNameLookup[name];

                public bool TryGetChipDescription(string name, out ChipDescription description) => descriptionFromNameLookup.TryGetValue(name, out description);

                public void RemoveChip(string chipName)
                {
                        allChips.RemoveAll(c => c.NameMatch(chipName));
                        localChipNames.Remove(chipName);
                        RebuildChipDescriptionLookup();
                }

                public void NotifyChipSaved(ChipDescription description)
                {
                        // Replace chip description if already exists
                        bool foundChip = false;

                        for (int i = 0; i < allChips.Count; i++)
                        {
                                if (allChips[i].NameMatch(description.Name))
                                {
                                        allChips[i] = description;
                                        foundChip = true;
                                        break;
                                }
                        }

                        // Otherwise add as new description
                        if (!foundChip) AddChipToLibrary(description);
                        localChipNames.Add(description.Name);

                        RebuildChipDescriptionLookup();
                }

                public void NotifyChipRenamed(ChipDescription description, string nameOld)
                {
                        // Replace chip description
                        for (int i = 0; i < allChips.Count; i++)
                        {
                                if (allChips[i].NameMatch(nameOld))
                                {
                                        allChips[i] = description;
                                        break;
                                }
                        }

                        localChipNames.Remove(nameOld);
                        localChipNames.Add(description.Name);

                        RebuildChipDescriptionLookup();
                }

                public string[] GetAllCustomChipNames()
                {
                        List<string> customChipNames = new();

                        foreach (ChipDescription chip in allChips)
                        {
                                if (IsLocalChip(chip.Name))
                                {
                                        customChipNames.Add(chip.Name);
                                }
                        }

                        return customChipNames.ToArray();
                }

                // Returns the descriptions of all chips that use the given chip as a direct subchip.
                public ChipDescription[] GetDirectParentChips(string chipName)
                {
                        List<ChipDescription> parents = new();

                        foreach (ChipDescription other in allChips)
                        {
                                if (other.SubChips == null) continue;
                                if (other.SubChips.Any(subchip => ChipDescription.NameMatch(subchip.Name, chipName)))
                                {
                                        parents.Add(other);
                                }
                        }

                        return parents.ToArray();
                }

                void AddChipToLibrary(ChipDescription description, bool hidden = false)
                {
                        if (hidden) hiddenChips.Add(description);
                        else allChips.Add(description);
                }
        }
}
