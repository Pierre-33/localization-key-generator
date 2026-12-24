using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using Dino.LocalizationKeyGenerator.Editor.Settings;
using Dino.LocalizationKeyGenerator.Editor.Solvers;
using Dino.LocalizationKeyGenerator.Editor.Utility;
using Dino.LocalizationKeyGenerator.Ollama;
using Sirenix.OdinInspector.Editor;
using Sirenix.OdinInspector.Editor.Drawers;
using Sirenix.Utilities.Editor;
using UnityEditor;
using UnityEngine;
using UnityEngine.Localization;

namespace Dino.LocalizationKeyGenerator.Editor.UI {
    internal class AutoKeyUi {
        private const string TextControlNamePrefix = "LocalizationText";

        private static string[] _tabLabels;

        private readonly KeySolver _keySolver;
        private readonly InspectorProperty _property;
        private readonly AutoKeyAttribute _attribute;
        private readonly Styles _styles;
        private readonly IStringTableEditor _editor;

        private long _settingsVersionOnPrevKeySolverRun = -1;   
        private bool _displayRichText = false;     
        private AutoKeyUiMode _mode;
        private readonly Dictionary<string, LocaleControlData> _localeControlsData = new ();
        private UnityEngine.Object _displayedCollection;
        private string _displayedKey;

        private class LocaleControlData
        {
            public enum State
            {
                None,
                Translating,
                SpellChecking
            }
            public LocaleControlData(LocaleIdentifier locale) {
                this.locale = locale;
            }
            public bool HasPendingRequest() => state != State.None;
            public string GetStateString() {
                return state switch {
                    State.Translating => $"Translating with {LocalizationKeyGeneratorSettings.Instance.OllamaSettings.ollamaModel}...",
                    State.SpellChecking => $"Spell Checking with {LocalizationKeyGeneratorSettings.Instance.OllamaSettings.ollamaModel}...",
                    _ => string.Empty
                };
            }
            public void ClearRequest() {
                state = State.None;
                requestResult = null;
                requestVersion++;
            }
            public int requestVersion;
            public string originalText;
            public Rect controlRect;
            public OllamaWrapper.RequestResult requestResult;
            public State state;
            public LocaleIdentifier locale;
            public string snippetToInsert;
            public int snippetInsertIndex = -1;
            public int snippetDeleteCount = 0;
        }

        #region Initialization

        public AutoKeyUi(InspectorProperty property, AutoKeyAttribute attr, IStringTableEditor editor, Styles styles) {
            _keySolver = new KeySolver();
            _property = property;
            _attribute = attr;
            _editor = editor;
            _styles = styles;
            InitializeModeTabs();
        }

        private void InitializeModeTabs() {
            _tabLabels = _tabLabels ?? Enum.GetNames(typeof(AutoKeyUiMode));
            _mode = _attribute.IsDefaultTabAuto ? AutoKeyUiMode.Auto : AutoKeyUiMode.Manual;
        }

        #endregion
        
        #region Draw

        public void DrawModeSelector(out AutoKeyUiMode mode) {
            BeginIndentedGroup();

            var selectedTab = (int) _mode;
            selectedTab = GUILayout.Toolbar(selectedTab, _tabLabels, EditorStyles.miniButton);
            _mode = (AutoKeyUiMode) selectedTab;
            mode = _mode;

            EndIndentedGroup();
        }

        public void DrawErrors() {
            var errors = _keySolver.GetErrors();
            if (string.IsNullOrEmpty(errors) == false) {
                EditorGUILayout.LabelField(new GUIContent(errors, _styles.WarningIcon), _styles.ErrorStyle);
            }
        }

        public void DrawKeySelector() {
            DrawTablePopup();
            DrawKey();
        }

        public void DrawText() {
            var collection = _editor.Collection;
            var key = _editor.EntryKey;
            if (collection != _displayedCollection || key != _displayedKey) {
                _localeControlsData.Clear();
                _displayedCollection = collection;
                _displayedKey = key;
            }

            foreach (var locale in _editor.PreviewLocales) DrawLocale(locale, key);
        }

        private void DrawTablePopup() {
            var collections = _editor.Collections.Where(item => item).ToArray();
            var labels = collections.Select(_editor.GetCollectionName).Prepend("None").ToArray();
            var collection = _editor.Collection;
            var previousIndex = Array.IndexOf(collections, collection) + 1;
            using (new EditorGUILayout.HorizontalScope()) {
                GUILayout.Label("Table", _styles.LabelStyle, _styles.LabelOptions);
                int selectedIndex;
                BeginIgnoreIndent();
                try {
                    selectedIndex = EditorGUILayout.Popup(previousIndex, labels, _styles.FlexibleContentOptions);
                } finally {
                    EndIgnoreIndent();
                }
                if (selectedIndex != previousIndex) {
                    _editor.SetCollection(selectedIndex == 0 ? null : collections[selectedIndex - 1]);
                    GUIUtility.ExitGUI();
                }
                if (collection && GUILayout.Button(_styles.EditTableButton, _styles.ButtonStyle, _styles.SquareContentOptions))
                    _editor.OpenCollection(collection);
            }
        }

        private bool CheckForBrackets() => _editor.PreviewLocales.Select(_editor.GetText)
            .Any(text => text != null && text.Contains("{") && text.Contains("}"));

        private void DrawKey() {
            if (!_editor.Collection) return;
            var entryKey = _editor.EntryKey;
            var hasEntry = entryKey != null;
            var keyText = entryKey ?? "None";

            EditorGUILayout.BeginHorizontal();
            GUILayout.Label(new GUIContent($"Key: {keyText}", tooltip: keyText), _styles.LabelStyle, _styles.LabelOptions);

            if (hasEntry == false && GUILayout.Button("Generate", _styles.ButtonStyle, _styles.FlexibleContentOptions)) {
                if (TryCreateUniqueLocalizationKey(oldKey: null, out var key)) {
                    _editor.CreateEntry(key);
                }
            }

            var findButtonContent = new GUIContent("Find", "Find existing key in table");
            if (hasEntry == false && GUILayout.Button(findButtonContent, _styles.ButtonStyle, _styles.FlexibleContentOptions)) {
                if (TryCreateLocalizationKey(_attribute.Format, out var key)) {
                    if (_editor.ContainsKey(key)) {
                        _editor.AssignEntry(key);
                    }
                    else {
                        Debug.Log($"Unable to find an existing entry with the key '{key}'");
                    }
                }
            }

            if (hasEntry && GUILayout.Button("Regenerate", _styles.ButtonStyle, _styles.FlexibleContentOptions)) {
                if (TryCreateUniqueLocalizationKey(entryKey, out var key)) {
                    _editor.RenameEntry(key);
                }
            }

            if (hasEntry) {

                var initialColor = GUI.color;
                if (_displayRichText) {
                    GUI.color = Color.lightGray;
                }
                
                if (GUILayout.Button(new GUIContent("R", "Display as Rich Text"), _styles.SquareContentOptions)) {                    
                    _displayRichText = !_displayRichText;
                }
                GUI.color = initialColor;

                bool isSmart = _editor.IsSmart;
                string smartButtonTooltip = "Toggle Smart String for all languages";
                
                if (isSmart) {
                    GUI.color = Color.lightGray;
                }
                else if (CheckForBrackets()) {
                    GUI.color = Color.red;
                    smartButtonTooltip = "One of your locale contains brackets, and Smart is not active";
                }
                
                if (GUILayout.Button(new GUIContent("S", smartButtonTooltip), _styles.SquareContentOptions)) {                    
                    _editor.SetSmart(!isSmart);
                }
                GUI.color = initialColor;

                if (GUILayout.Button(new GUIContent("❐", "Duplicate table entry"), _styles.SquareContentOptions)) {
                    if (TryCreateUniqueLocalizationKey(oldKey: null, out var key)) {
                        _editor.DuplicateEntry(key);
                    }
                }
                
                if (GUILayout.Button(new GUIContent("○", "Set reference empty"), _styles.SquareContentOptions)) {
                    _editor.AssignEntry(null);
                }

                if (GUILayout.Button(new GUIContent("✕", "Remove table entry"), _styles.SquareContentOptions)) {
                    _editor.RemoveEntry();
                }
            }
            else {
                SkipButtonControl();
                SkipButtonControl();
                SkipButtonControl();
            }

            EditorGUILayout.EndHorizontal();
        }

        string HighlightTextDifference(string oldText, string newText)
        {
            // Compute the LCS table
            int[,] lcs = new int[oldText.Length + 1, newText.Length + 1];
            for (int i = 1; i <= oldText.Length; i++) {
                for (int j = 1; j <= newText.Length; j++) {
                    if (oldText[i - 1] == newText[j - 1]) {
                        lcs[i, j] = lcs[i - 1, j - 1] + 1;
                    } else {
                        lcs[i, j] = Mathf.Max(lcs[i - 1, j], lcs[i, j - 1]);
                    }
                }
            }

            // Create arrays to track which characters are part of the common subsequence
            bool[] inLcsOld = new bool[oldText.Length];
            bool[] inLcsNew = new bool[newText.Length];

            // Backtrack to find the LCS and mark common characters
            // We'll backtrack from the end to prefer keeping later characters 
            // (making the algorithm prefer marking earlier duplicate characters as deleted)
            int x = oldText.Length, y = newText.Length;
            
            // Create a copy of the LCS table for reverse traversal
            int[,] rlcs = new int[oldText.Length + 1, newText.Length + 1];
            for (int i = 0; i <= oldText.Length; i++) {
                for (int j = 0; j <= newText.Length; j++) {
                    rlcs[i, j] = lcs[i, j];
                }
            }
            
            // First pass - mark the optimal LCS elements from the end
            while (x > 0 && y > 0) {
                if (oldText[x - 1] == newText[y - 1]) {
                    inLcsOld[x - 1] = true;
                    inLcsNew[y - 1] = true;
                    x--;
                    y--;
                } else if (rlcs[x - 1, y] >= rlcs[x, y - 1]) {
                    x--;
                } else {
                    y--;
                }
            }
            
            // Build the result showing both additions and replacements
            var result = new System.Text.StringBuilder();
            int oldIndex = 0, newIndex = 0;
            
            // Diff algorithm that shows both additions and replacements
            while (oldIndex < oldText.Length || newIndex < newText.Length) {
                // Case 1: Characters match in both strings
                if (oldIndex < oldText.Length && newIndex < newText.Length && 
                    inLcsOld[oldIndex] && inLcsNew[newIndex]) {
                    result.Append(oldText[oldIndex]);
                    oldIndex++;
                    newIndex++;
                }
                // Case 2: Check for character replacement (one character removed and replaced by one or more characters)
                else if (oldIndex < oldText.Length && !inLcsOld[oldIndex] &&
                         newIndex < newText.Length && !inLcsNew[newIndex]) {
                    // This is a replacement - highlight new character(s) without striking out the old
                    // We'll collect all consecutive replacement characters
                    int startNewIndex = newIndex;
                    while (newIndex < newText.Length && !inLcsNew[newIndex]) {
                        newIndex++;
                    }
                    
                    result.Append($"<b><color=white>{newText.Substring(startNewIndex, newIndex - startNewIndex)}</color></b>");
                    oldIndex++; // Skip the old character
                }
                // Case 3: Character was deleted from old text with no replacement
                else if (oldIndex < oldText.Length && !inLcsOld[oldIndex]) {
                    result.Append($"<b><s><color=white>{oldText[oldIndex]}</color></s></b>");
                    oldIndex++;
                }
                // Case 4: Character was added in new text (not replacing anything)
                else if (newIndex < newText.Length && !inLcsNew[newIndex]) {
                    result.Append($"<b><color=white>{newText[newIndex]}</color></b>");
                    newIndex++;
                }
                // Skip past any other characters
                else {
                    if (oldIndex < oldText.Length) oldIndex++;
                    if (newIndex < newText.Length) newIndex++;
                }
            }

            return result.ToString();
        }

        private void DrawLocale(LocaleIdentifier locale, string key) {
            var textControlName = GetTextControlName(locale);
            // Create a new control data if needed
            if (_localeControlsData.TryGetValue(textControlName, out LocaleControlData controlData) == false)
            {
                controlData = new LocaleControlData(locale);
                _localeControlsData.Add(textControlName, controlData);
            }

            HandleMenuClick(controlData);
            EditorGUI.BeginChangeCheck();
            BeginVerticalContentSizeFitter();
            
            GUI.SetNextControlName(textControlName);

            var originalText = _editor.GetText(locale) ?? string.Empty;
            var oldText = originalText;

            bool forceApplyChange = false;
            bool highlightDifference = false;
            if (controlData.HasPendingRequest()) {
                if (controlData.requestResult != null) {
                    if (controlData.requestResult.success && !string.IsNullOrEmpty(controlData.requestResult.result) &&
                        controlData.state == LocaleControlData.State.SpellChecking)
                    {
                        // Highlight the difference between the old and new text
                        oldText = HighlightTextDifference(oldText, controlData.requestResult.result);
                        highlightDifference = true;
                    }
                    else
                    {
                        oldText = controlData.requestResult.result;
                    }
                }
                else {
                    oldText = controlData.GetStateString();
                }
            } else if (controlData.snippetToInsert != null && originalText == controlData.originalText) {
                //Insert snippet at cursor position, replacing selection if any
                if (controlData.snippetDeleteCount > 0)
                    oldText = oldText.Remove(controlData.snippetInsertIndex, controlData.snippetDeleteCount);
                oldText = oldText.Insert(controlData.snippetInsertIndex, controlData.snippetToInsert);
                forceApplyChange = true;
            }
            controlData.snippetToInsert = null;
            controlData.snippetInsertIndex = -1;
            controlData.snippetDeleteCount = 0;

            bool isReadOnly = controlData.HasPendingRequest();

            string newText;
            using (new EditorGUI.DisabledScope(isReadOnly))
                newText = EditorGUILayout.TextArea(oldText, (_displayRichText || highlightDifference) ? _styles.RichTextStyle : _styles.TextStyle, _styles.TextOptions);

            var textRect = GUILayoutUtility.GetLastRect();
            if (Event.current.type == EventType.Repaint) controlData.controlRect = textRect;
            var isTextSelected = GUI.GetNameOfFocusedControl() == textControlName;
            EditorGUI.LabelField(textRect, locale.Code, isTextSelected ? _styles.SelectedLocaleMarkerStyle : _styles.NormalLocaleMarkerStyle);

            if (controlData.HasPendingRequest()) {
                GUILayout.BeginHorizontal(); 
                GUILayout.FlexibleSpace();           
                if (GUILayout.Button("Cancel",GUILayout.Width(75))) {
                    controlData.ClearRequest();                    
                }
                bool canAccept = controlData.requestResult?.success == true &&
                    !string.IsNullOrWhiteSpace(controlData.requestResult.result) && originalText == controlData.originalText;
                using (new EditorGUI.DisabledScope(!canAccept)) {
                    if (GUILayout.Button("Accept",GUILayout.Width(75))) {
                        newText = controlData.requestResult.result;
                        controlData.ClearRequest();
                        forceApplyChange = true;
                    }
                }
                GUILayout.EndHorizontal();                
            }

            EndVerticalContentSizeFitter();

            bool edited = EditorGUI.EndChangeCheck();
            if (!(forceApplyChange || (!isReadOnly && edited)) || newText == originalText) return;
            bool createEntry = key == null;
            if (createEntry && !TryCreateUniqueLocalizationKey(oldKey: null, out key)) return;
            _editor.SetText(locale, key, newText);
            
            if (createEntry) GUIUtility.ExitGUI();
        }

        private string GetTextControlName(LocaleIdentifier locale) {
            return $"{TextControlNamePrefix}@{_property.Path}-{locale.Code}";
        }

        #endregion

        #region Context menu
        private void HandleMenuClick(LocaleControlData control) {
            var evt = Event.current;
            var rect = control.controlRect;
            if (!rect.Contains(evt.mousePosition)) return;
            var badge = new Rect(rect.xMax - 26, rect.y, 26, EditorGUIUtility.singleLineHeight);
            bool badgeClick = evt.type == EventType.MouseDown && evt.button == 0 && !evt.control &&
                badge.Contains(evt.mousePosition) && !control.HasPendingRequest();
            // TextArea can consume context clicks that Odin did not handle first.
            if (evt.type == EventType.ContextClick || (evt.type == EventType.MouseDown && evt.button == 1) || badgeClick) {
                var menu = PropertyContextMenuDrawer.FillUnityContextMenu(_property, new GenericMenu());
                _property.PopulateGenericMenu(menu);
                menu.ShowAsContext();
                evt.Use();
            }
        }

        public void PopulateGenericMenu(GenericMenu menu) {
            if (_mode != AutoKeyUiMode.Auto || Event.current == null || _editor.Collection != _displayedCollection ||
                _editor.EntryKey != _displayedKey) return;
            var control = _localeControlsData.Values.FirstOrDefault(row => row.controlRect.Contains(Event.current.mousePosition));
            var locales = _editor.PreviewLocales;
            if (control == null || control.HasPendingRequest() || !locales.Contains(control.locale)) return;

            var text = _editor.GetText(control.locale) ?? string.Empty;
            var targets = locales.Where(locale => locale != control.locale).ToArray();
            if (menu.GetItemCount() > 0) menu.AddSeparator("");
            var translate = new GUIContent("Translate in other languages");
            var spellCheck = new GUIContent("Spell Check");
            if (string.IsNullOrWhiteSpace(text) || targets.Length == 0) menu.AddDisabledItem(translate);
            else menu.AddItem(translate, false, () => {
                foreach (var locale in targets) RequestSuggestion(control.locale, locale, text);
            });
            if (string.IsNullOrWhiteSpace(text)) menu.AddDisabledItem(spellCheck);
            else menu.AddItem(spellCheck, false, () => RequestSuggestion(control.locale, control.locale, text));
            AddSnippets(menu, control, text);
        }

        private void RequestSuggestion(LocaleIdentifier source, LocaleIdentifier target, string text) {
            if (!_localeControlsData.TryGetValue(GetTextControlName(target), out var control)) return;
            control.ClearRequest();
            var version = control.requestVersion;
            control.originalText = _editor.GetText(target) ?? string.Empty;
            bool spellCheck = source == target;
            control.state = spellCheck ? LocaleControlData.State.SpellChecking : LocaleControlData.State.Translating;
            void Complete(OllamaWrapper.RequestResult result) {
                if (control.requestVersion != version) return;
                control.requestResult = result;
                GUIHelper.RequestRepaint();
            }
            if (spellCheck) OllamaWrapper.RequestSpellCheck(text, source, Complete);
            else OllamaWrapper.RequestTranslation(text, source, target, Complete);
        }

        private void AddSnippets(GenericMenu menu, LocaleControlData control, string text) {
            var names = _attribute.SnippetsCollections;
            if (names == null || names.Length == 0) return;
            var editor = typeof(EditorGUI).GetField("activeEditor", BindingFlags.Static | BindingFlags.NonPublic)?.GetValue(null) as TextEditor;
            bool hasSelection = editor != null && control.controlRect.Contains(editor.position.position) && editor.text == text;
            int cursor = hasSelection ? Mathf.Clamp(editor.cursorIndex, 0, text.Length) : text.Length;
            int anchor = hasSelection ? Mathf.Clamp(editor.selectIndex, 0, text.Length) : cursor;
            menu.AddSeparator("");
            foreach (var name in names) {
                var collection = LocalizationKeyGeneratorSettings.Instance.GetSnippetsCollection(name);
                if (collection == null) {
                    menu.AddDisabledItem(new GUIContent($"Missing Snippets Collection: {name}"));
                    continue;
                }
                foreach (var snippet in collection.snippets) {
                    string label = string.IsNullOrEmpty(snippet.displayName) ? snippet.snippet : snippet.displayName;
                    string path = collection.subMenu ? $"{name}/Paste: {label}" : $"Paste: {label}";
                    menu.AddItem(new GUIContent(path), false, () => {
                        bool wrapsSelection = snippet.snippet.Contains("@");
                        int start = Math.Min(cursor, anchor);
                        int length = Math.Abs(cursor - anchor);
                        control.originalText = text;
                        control.snippetInsertIndex = wrapsSelection ? start : cursor;
                        control.snippetDeleteCount = wrapsSelection ? length : 0;
                        control.snippetToInsert = wrapsSelection ? snippet.snippet.Replace("@", text.Substring(start, length)) : snippet.snippet;
                    });
                }
            }
        }
        #endregion
        
        #region Update

        public void Update() {
            CheckForErrors();
        }

        private void CheckForErrors() {
            if (_settingsVersionOnPrevKeySolverRun == LocalizationKeyGeneratorSettings.Instance.Version)
                return;

            _settingsVersionOnPrevKeySolverRun = LocalizationKeyGeneratorSettings.Instance.Version;
            _keySolver.CheckForErrors(_property, _attribute.Format);
        }
        
        #endregion
        
        #region Localization tools

        private bool TryCreateLocalizationKey(string keyFormat, out string key) {
            _settingsVersionOnPrevKeySolverRun = LocalizationKeyGeneratorSettings.Instance.Version;
            return _keySolver.TryCreateKey(_property, keyFormat, out key);
        }

        private bool TryCreateUniqueLocalizationKey(string oldKey, out string key) {
            _settingsVersionOnPrevKeySolverRun = LocalizationKeyGeneratorSettings.Instance.Version;
            return _keySolver.TryCreateUniqueKey(_property, _attribute.Format, _editor.ContainsKey, oldKey, out key);
        }

        #endregion

        #region Layout

        private void SkipButtonControl() {
            GUI.Button(new Rect(), GUIContent.none);
        }

        private void BeginIndentedGroup() {
            SirenixEditorGUI.BeginIndentedVertical();
        }

        private void EndIndentedGroup() {
            SirenixEditorGUI.EndIndentedVertical();
        }
        
        private void BeginVerticalContentSizeFitter() {
            GUILayout.BeginVertical(_styles.ContentSizeFitterOptions);
        }

        private void EndVerticalContentSizeFitter() {
            GUILayout.EndVertical();
        }

        private void BeginIgnoreIndent() {
            GUIHelper.PushIndentLevel(EditorGUI.indentLevel);
            EditorGUI.indentLevel = 0;
        }

        private void EndIgnoreIndent() {
            GUIHelper.PopIndentLevel();
        }
        
        #endregion
    }
}
