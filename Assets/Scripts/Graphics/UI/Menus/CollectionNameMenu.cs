using DLS.Description;
using DLS.Game;
using Seb.Types;
using Seb.Vis;
using Seb.Vis.UI;
using UnityEngine;

namespace DLS.Graphics
{
        public static class CollectionNameMenu
        {
                const int MaxNameLength = 24;
                static readonly UIHandle ID_NameField = new("CollectionNameMenu_NameField");

                public static void OnMenuOpened()
                {
                        InputFieldState inputFieldState = UI.GetInputFieldState(ID_NameField);
                        inputFieldState.ClearText();
                }

                public static void DrawMenu()
                {
                        UI.DrawFullscreenPanel(DrawSettings.ActiveUITheme.MenuBackgroundOverlayCol);
                        const float spacing = 0.8f;

                        InputFieldTheme inputTheme = DrawSettings.ActiveUITheme.ChipNameInputField;
                        Draw.ID panelID = UI.ReservePanel();

                        using (UI.BeginBoundsScope(true))
                        {
                                Vector2 unpaddedSize = Draw.CalculateTextBoundsSize(new string('W', MaxNameLength), inputTheme.fontSize, inputTheme.font);
                                const float padX = 2.25f;
                                Vector2 inputFieldSize = unpaddedSize + new Vector2(padX, 2.25f);
                                Vector2 pos = MenuHelper.PopupCentre(4);
                                Vector2 headerTopLeft = new(pos.x - inputFieldSize.x / 2f, pos.y + inputFieldSize.y / 2f + 3f);
                                SandwiredUI.DrawSectionHeader("NEW COLLECTION", headerTopLeft, inputFieldSize.x, true);

                                InputFieldState inputFieldState = UI.InputField(ID_NameField, inputTheme, pos, inputFieldSize, string.Empty, Anchor.Centre, padX / 2, ValidateNameInput, true);
                                Bounds2D inputFieldBounds = UI.PrevBounds;
                                string newName = inputFieldState.text.Trim();
                                bool valid = IsValidName(newName);

                                Vector2 buttonsTopLeft = UI.PrevBounds.BottomLeft + Vector2.down * spacing;
                                MenuHelper.CancelConfirmResult result = MenuHelper.DrawCancelConfirmButtons(buttonsTopLeft, inputFieldBounds.Width, false, false, canConfirm: valid, confirmLabel: "CREATE");

                                MenuHelper.DrawReservedMenuPanel(panelID, UI.GetCurrentBoundsScope());

                                if (KeyboardShortcuts.CancelShortcutTriggered || result == MenuHelper.CancelConfirmResult.Cancel) Cancel();
                                else if (valid && (KeyboardShortcuts.ConfirmShortcutTriggered || result == MenuHelper.CancelConfirmResult.Confirm)) Confirm(newName);
                        }
                }

                static void Confirm(string name)
                {
                        Project project = Project.ActiveProject;
                        project.description.ChipCollections.Add(new ChipCollection(name));
                        project.SetStarred(name, true, true, autoSave: false);
                        project.SaveCurrentProjectDescription();
                        UIDrawer.SetActiveMenu(UIDrawer.MenuType.None);
                }

                static void Cancel()
                {
                        UIDrawer.SetActiveMenu(UIDrawer.MenuType.None);
                }

                static bool ValidateNameInput(string name) => name.Length <= MaxNameLength;

                static bool IsValidName(string name)
                {
                        if (string.IsNullOrWhiteSpace(name) || name.Length > MaxNameLength) return false;
                        foreach (ChipCollection collection in Project.ActiveProject.description.ChipCollections)
                        {
                                if (ChipDescription.NameMatch(collection.Name, name)) return false;
                        }

                        return true;
                }
        }
}
