using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using DLS.Description;
using DLS.SaveSystem;
using UnityEngine;

namespace DLS.Game
{
	// Keeps ROM chips that take their contents from a file up to date. The files are in the
	// project's Programs folder; when one changes, every ROM that uses it, however deep inside
	// other chips, gets its new contents and the simulation starts again.
	public class ProgramFiles
	{
		const float CheckSeconds = 0.5f;

		class CachedFile
		{
			public DateTime Written;
			public long Length;
			public uint[] Words; // null if the file could not be read
			public string Error;
		}

		readonly Project project;
		readonly Dictionary<string, CachedFile> cache = new();
		float nextCheck;

		public ProgramFiles(Project project) => this.project = project;

		public string Folder => Path.Combine(SavePaths.GetProjectPath(project.description.ProjectName), "Programs");

		public string[] ListFiles()
		{
			try
			{
				if (!Directory.Exists(Folder)) return Array.Empty<string>();
				return Directory.GetFiles(Folder).Select(path => Path.GetFileName(path)).Where(ProgramFile.IsProgramFile).OrderBy(name => name, StringComparer.OrdinalIgnoreCase).ToArray();
			}
			catch (IOException)
			{
				return Array.Empty<string>();
			}
		}

		public void OpenFolder()
		{
			Directory.CreateDirectory(Folder);
			Main.OpenFolder(Folder);
		}

		// The words of a file, or null and why not.
		public uint[] Read(string fileName, out string error)
		{
			CachedFile file = ReadCached(fileName);
			error = file.Error;
			return file.Words;
		}

		CachedFile ReadCached(string fileName)
		{
			try
			{
				FileInfo info = new(SavePaths.CombineContained(Folder, fileName));
				if (!info.Exists) return new CachedFile { Error = "the file is missing" };
				if (cache.TryGetValue(fileName, out CachedFile known) && known.Written == info.LastWriteTimeUtc && known.Length == info.Length) return known;

				CachedFile read = new() { Written = info.LastWriteTimeUtc, Length = info.Length };
				try
				{
					if (info.Length > 4_000_000) throw new InvalidDataException("the file is too big");
					read.Words = ProgramFile.Read(fileName, File.ReadAllBytes(info.FullName));
				}
				catch (InvalidDataException e)
				{
					read.Error = e.Message;
				}

				cache[fileName] = read;
				return read;
			}
			catch (Exception)
			{
				// Being written right now, most likely: the next check tries again.
				return new CachedFile { Error = "the file could not be read" };
			}
		}

		public void Update()
		{
			if (Time.unscaledTime < nextCheck) return;
			nextCheck = Time.unscaledTime + CheckSeconds;
			if (UIDrawerBusy) return;

			bool changed = false;
			foreach (ChipDescription chip in project.chipLibrary.allChips)
			{
				if (project.chipLibrary.IsExternalChip(chip.Name)) continue;
				SubChipDescription[] subChips = chip.SubChips;
				if (subChips == null) continue;

				for (int i = 0; i < subChips.Length; i++)
				{
					if (string.IsNullOrEmpty(subChips[i].RomFile)) continue;
					uint[] data = subChips[i].InternalData;
					if (!TryGetNewContents(subChips[i].RomFile, subChips[i].RomFileStart, data, out uint[] contents)) continue;
					subChips[i].InternalData = contents;
					changed = true;
				}
			}

			foreach (SubChipInstance subChip in project.EditedChip.GetSubchips())
			{
				if (string.IsNullOrEmpty(subChip.RomFile)) continue;
				if (!TryGetNewContents(subChip.RomFile, subChip.RomFileStart, subChip.InternalData, out uint[] contents)) continue;
				Array.Copy(contents, subChip.InternalData, subChip.InternalData.Length);
				changed = true;
			}

			if (changed) project.RestartSimulation();
		}

		// While a ROM is open in its editor, it is left alone.
		static bool UIDrawerBusy => Graphics.UIDrawer.ActiveMenu == Graphics.UIDrawer.MenuType.RomEdit;

		bool TryGetNewContents(string fileName, int start, uint[] current, out uint[] contents)
		{
			contents = null;
			if (current == null) return false;
			uint[] words = Read(fileName, out _);
			if (words == null) return false;

			contents = ProgramFile.Slice(words, start, current.Length);
			return !contents.SequenceEqual(current);
		}
	}
}
