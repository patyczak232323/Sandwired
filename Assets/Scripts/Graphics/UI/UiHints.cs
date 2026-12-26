using DLS.Description;
using DLS.Game;
using UnityEngine;

namespace DLS.Graphics
{
        // Player hints can be dismissed with the X on the hint itself, like an advert. The same
        // switch is in Settings, so they can be brought back later.
        public static class UiHints
        {
                public static bool Enabled => !Main.ActiveAppSettings.DisableHints;

                public static void HideAll()
                {
                        AppSettings settings = Main.ActiveAppSettings;
                        if (settings.DisableHints) return;

                        settings.DisableHints = true;
                        Main.SaveAppSettings(settings);
                }

                // Call after the hint has been drawn. Returns true on the frame it was dismissed.
                public static bool CloseButton(Vector2 topLeft, float size = 1.8f)
                {
                        if (!Enabled) return false;

                        Vector2 buttonSize = new(size, size);
                        bool pressed = MobileUI.IsActive
                                ? MobileTheme.IconButton(null, MobileIcon.Close, MobileTheme.Quiet, topLeft, buttonSize)
                                : DesktopTheme.IconButton(null, MobileIcon.Close, DesktopTheme.Quiet, topLeft, buttonSize);
                        if (pressed) HideAll();
                        return pressed;
                }
        }
}
