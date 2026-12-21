// Unity keeps Application.persistentDataPath in an in-memory file system on WebGL.
// FS.syncfs(false) copies it to IndexedDB so projects survive a page reload.
mergeInto(LibraryManager.library, {
  SandwiredSyncFS: function () {
    FS.syncfs(false, function (err) {
      if (err) console.warn("Sandwired: could not save to browser storage", err);
    });
  },

  // Unity's own clipboard does not leave the page. Browsers allow this right after a click.
  SandwiredCopyText: function (text) {
    var value = UTF8ToString(text);
    if (navigator.clipboard && navigator.clipboard.writeText) {
      navigator.clipboard.writeText(value).catch(function (err) {
        console.warn("Sandwired: could not copy", err);
      });
    }
  }
});
