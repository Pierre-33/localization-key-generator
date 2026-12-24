#if UNITY_6000_7_OR_NEWER
using System;
using System.Collections.Generic;
using System.Linq;
using Dino.LocalizationKeyGenerator.Editor.Settings;
using Dino.LocalizationKeyGenerator.Editor.Solvers;
using Dino.LocalizationKeyGenerator.Ollama;
using Sirenix.OdinInspector;
using Sirenix.OdinInspector.Editor;
using Sirenix.OdinInspector.Editor.Drawers;
using Unity.Localization;
using Unity.Localization.Editor;
using UnityEditor;
using UnityEngine;
using Object = UnityEngine.Object;
using Locale = UnityEngine.Localization.LocaleIdentifier;
using Entry = Unity.Localization.SharedTableData.SharedTableEntry;

namespace Dino.LocalizationKeyGenerator.Editor {

// Unity exposes a table GUID as a single value; Odin cannot read its internal data children.
internal sealed class LocalizationTableGuidPropertyProcessor : OdinPropertyProcessor<GUID>
{
    public override bool CanProcessForProperty(InspectorProperty property)
        => property.Name == "m_TableCollectionNameGuid" &&
           property.Parent?.ValueEntry?.TypeOfValue == typeof(TableReference);

    public override void ProcessMemberProperties(List<InspectorPropertyInfo> properties)
        => properties.Clear();
}

// Unity's native LocalizedString drawer only implements UI Toolkit.
internal sealed class RuntimeLocalizedStringAttributeProcessor : OdinAttributeProcessor<LocalizedString>
{
    public override void ProcessSelfAttributes(InspectorProperty property, List<Attribute> attributes)
    {
        if (!attributes.OfType<DrawWithVisualElementsAttribute>().Any())
            attributes.Add(new DrawWithVisualElementsAttribute());
    }
}

[DrawerPriority(DrawerPriorityLevel.WrapperPriority)]
internal sealed class RuntimeAutoKeyDrawer : OdinAttributeDrawer<AutoKeyAttribute, LocalizedString>, IDefinesGenericMenuItems
{
    static KeySolver keySolver;
    static readonly string[] Modes = { "Auto", "Manual" };
    int mode;
    bool richText;
    GUIStyle textStyle;
    readonly Dictionary<ResourceTable, Suggestion> suggestions = new();
    readonly Dictionary<ResourceTable, Rect> translationRects = new();
    ResourceTableCollection displayedCollection;
    Entry displayedEntry;

    sealed class Suggestion
    {
        public long Id;
        public string Original;
        public OllamaWrapper.RequestResult Result;
    }

    protected override void Initialize()
    {
        mode = Attribute.IsDefaultTabAuto ? 0 : 1;
    }

    protected override void DrawPropertyLayout(GUIContent label)
    {
        if (Event.current.type == EventType.Repaint) translationRects.Clear();
        if (Property.Tree.WeakTargets.Count != 1 || Property.Tree.WeakTargets[0] is not Object owner)
        {
            CallNextDrawer(label);
            return;
        }
        if (label != null)
        {
            Property.State.Expanded = EditorGUILayout.Foldout(Property.State.Expanded, label, true);
            if (!Property.State.Expanded) return;
        }
        mode = GUILayout.Toolbar(mode, Modes, EditorStyles.miniButton);
        if (mode == 1)
        {
            CallNextDrawer(GUIContent.none);
            return;
        }
        using (new EditorGUILayout.VerticalScope(EditorStyles.helpBox))
            DrawAuto(owner);
    }

    void DrawAuto(Object owner)
    {
        var collections = LocalizationEditorSettings.GetCollections()
            .Where(c => c && c.SharedData).OrderBy(c => c.TableCollectionName).ToArray();
        var labels = collections.Select(c => c.TableCollectionName).Prepend("None").ToArray();
        var text = ValueEntry.SmartValue;
        var reference = text?.TableReference ?? default;
        int index = Array.FindIndex(collections, c => reference.ReferenceType == TableReference.Type.Guid
            ? c.SharedData.TableCollectionNameGuid == reference.TableCollectionNameGuid
            : c.TableCollectionName == reference.TableCollectionName);
        var collection = index < 0 ? null : collections[index];
        using (new EditorGUILayout.HorizontalScope())
        {
            int selected = EditorGUILayout.Popup("Table", index + 1, labels) - 1;
            if (selected != index)
            {
                Assign(owner, selected < 0 ? null : collections[selected], null);
                return;
            }
            if (collection && Tool("↗", "Open localization table"))
                AssetDatabase.OpenAsset(collection);
        }
        if (!collection)
        {
            if (!reference.IsEmpty) EditorGUILayout.HelpBox($"Unknown collection: {reference}", MessageType.Warning);
            return;
        }
        var shared = collection.SharedData;
        var id = text.TableEntryReference;
        var entry = id.KeyId != 0 ? shared.GetEntry(id.KeyId) :
            string.IsNullOrEmpty(id.Key) ? null : shared.GetEntry(id.Key);
        var solver = keySolver ??= new KeySolver();
        bool hasKey = solver.TryCreateKey(Property, Attribute.Format, out var key);
        using (new EditorGUILayout.HorizontalScope())
        {
            EditorGUILayout.LabelField(new GUIContent("Key: " + (entry?.Key ?? "None"), entry?.Key ?? key),
                GUILayout.Width(EditorGUIUtility.labelWidth));
            if (entry == null)
            {
                if (!hasKey)
                {
                    EditorGUILayout.LabelField(new GUIContent("Unresolved key format", solver.GetErrors()));
                    return;
                }
                if (GUILayout.Button("Generate", EditorStyles.miniButton) &&
                    solver.TryCreateUniqueKey(Property, Attribute.Format, name => shared.GetEntry(name) != null, null, out var uniqueKey))
                    Assign(owner, collection, Create(collection, uniqueKey, null));
                var existing = shared.GetEntry(key);
                using (new EditorGUI.DisabledScope(existing == null))
                    if (GUILayout.Button("Find", EditorStyles.miniButton)) Assign(owner, collection, existing);
                return;
            }
            using (new EditorGUI.DisabledScope(!hasKey))
            {
                if (GUILayout.Button("Regenerate", EditorStyles.miniButton) &&
                    solver.TryCreateUniqueKey(Property, Attribute.Format, name => shared.GetEntry(name) != null, entry.Key, out var uniqueKey) &&
                    uniqueKey != entry.Key)
                {
                    Undo.RecordObject(shared, "Rename localization key");
                    if (shared.RenameKey(entry.Id, uniqueKey))
                    {
                        EditorUtility.SetDirty(shared);
                        Assign(owner, collection, entry);
                    }
                }
            }
            richText = GUILayout.Toggle(richText, new GUIContent("R", "Preview rich text"), EditorStyles.miniButton, GUILayout.Width(28));
            bool smart = GUILayout.Toggle(entry.IsSmart, new GUIContent("S", "Smart String for all languages"), EditorStyles.miniButton, GUILayout.Width(28));
            if (smart != entry.IsSmart)
            {
                Undo.RecordObject(shared, "Toggle Smart String");
                entry.IsSmart = smart;
                EditorUtility.SetDirty(shared);
            }
            if (Tool("❐", "Duplicate table entry"))
            {
                if (solver.TryCreateUniqueKey(Property, Attribute.Format, name => shared.GetEntry(name) != null, null, out var uniqueKey))
                    Assign(owner, collection, Create(collection, uniqueKey, entry));
                return;
            }
            if (Tool("○", "Clear reference only"))
            {
                Assign(owner, collection, null);
                return;
            }
            if (Tool("×", "Delete key and translations") && EditorUtility.DisplayDialog("Delete localization key",
                $"Delete {entry.Key} in all languages? Other references to this key will break.", "Delete", "Cancel"))
            {
                RecordTables(collection, "Delete localization key");
                foreach (var table in collection.Tables) table.RemoveEntry(entry.Id);
                shared.RemoveKey(entry.Key);
                Assign(owner, collection, null);
                return;
            }
        }
        displayedCollection = collection;
        displayedEntry = entry;
        foreach (var table in GetPreviewTables(collection))
            DrawTranslation(collection, table, entry);
    }

    static IEnumerable<ResourceTable> GetPreviewTables(ResourceTableCollection collection)
    {
        var previewLocales = LocalizationKeyGeneratorSettings.Instance.PreviewLocales;
        return previewLocales.Count == 0
            ? collection.Tables.OrderBy(t => t.LocaleIdentifier.Code)
            : previewLocales.Select(locale => collection.Tables.FirstOrDefault(t => t.LocaleIdentifier.Code == locale.Code))
                .Where(table => table).Distinct();
    }

    static bool Tool(string icon, string tooltip) =>
        GUILayout.Button(new GUIContent(icon, tooltip), EditorStyles.miniButton, GUILayout.Width(28));

    void Assign(Object owner, ResourceTableCollection collection, Entry entry)
    {
        Undo.RecordObject(owner, "Assign localization key");
        var current = ValueEntry.SmartValue;
        // Replace the value so Odin records the change without losing serialized local variables.
        var text = current == null ? new LocalizedString() : JsonUtility.FromJson<LocalizedString>(JsonUtility.ToJson(current));
        text.SetReference(collection ? TableReference.FromGuid(collection.SharedData.TableCollectionNameGuid) : default,
            entry == null ? default(TableEntryReference) : entry.Id);
        ValueEntry.SmartValue = text;
        Property.Tree.ApplyChanges();
        if (PrefabUtility.IsPartOfPrefabInstance(owner)) PrefabUtility.RecordPrefabInstancePropertyModifications(owner);
        EditorUtility.SetDirty(owner);
        suggestions.Clear();
        GUI.FocusControl(null);
    }

    static void RecordTables(ResourceTableCollection collection, string action)
    {
        var assets = collection.Tables.Cast<Object>().Append(collection.SharedData).ToArray();
        Undo.RegisterCompleteObjectUndo(assets, action);
        foreach (var asset in assets) EditorUtility.SetDirty(asset);
    }

    static Entry Create(ResourceTableCollection collection, string key, Entry source)
    {
        RecordTables(collection, "Create localization key");
        var entry = collection.SharedData.AddKey(key);
        entry.IsSmart = source?.IsSmart ?? false;
        foreach (var table in collection.Tables)
        {
            var value = source == null ? "" : (table.GetEntry(source.Id) as IStringEntry)?.Value ?? "";
            table.AddStringEntry(entry.Key, value);
        }
        return entry;
    }

    static void Write(ResourceTable table, Entry entry, string value)
    {
        Undo.RecordObject(table, "Edit translation");
        if (table.GetEntry(entry.Id) is StringEntry existing) existing.Value = value;
        else table.AddStringEntry(entry.Key, value);
        EditorUtility.SetDirty(table);
    }

    void DrawTranslation(ResourceTableCollection collection, ResourceTable table, Entry entry)
    {
        var value = (table.GetEntry(entry.Id) as IStringEntry)?.Value ?? "";
        var code = table.LocaleIdentifier.Code;
        textStyle ??= new GUIStyle(EditorStyles.textArea) { wordWrap = true, padding = new RectOffset(4, 32, 2, 2) };
        textStyle.richText = richText;
        var rect = GUILayoutUtility.GetRect(new GUIContent(value), textStyle, GUILayout.ExpandWidth(true),
            GUILayout.MinHeight(EditorGUIUtility.singleLineHeight));
        var badge = new Rect(rect.xMax - 30, rect.y, 30, EditorGUIUtility.singleLineHeight);
        var evt = Event.current;
        if (evt.type == EventType.Repaint) translationRects[table] = rect;
        // If Odin hasn't handled the click, build the full menu before TextArea consumes it.
        if (rect.Contains(evt.mousePosition) && (evt.type == EventType.ContextClick ||
            (evt.type == EventType.MouseDown && evt.button == 1)))
        {
            var menu = PropertyContextMenuDrawer.FillUnityContextMenu(Property, new GenericMenu());
            Property.PopulateGenericMenu(menu);
            menu.ShowAsContext();
            evt.Use();
        }
        else if (evt.type == EventType.MouseDown && evt.button == 0 && !evt.control && badge.Contains(evt.mousePosition))
        {
            var menu = new GenericMenu();
            AddTools(menu, collection, table, entry, value, rect);
            menu.ShowAsContext();
            evt.Use();
        }
        var edited = EditorGUI.TextArea(rect, value, textStyle);
        GUI.Label(badge, new GUIContent(code, "Translation tools"), EditorStyles.centeredGreyMiniLabel);
        if (edited != value) Write(table, entry, edited);

        if (!suggestions.TryGetValue(table, out var suggestion) || suggestion.Id != entry.Id) return;
        var result = suggestion.Result;
        EditorGUILayout.HelpBox(result?.result ?? "Waiting for Ollama…",
            result?.success == false ? MessageType.Warning : MessageType.Info);
        using (new EditorGUILayout.HorizontalScope())
        {
            using (new EditorGUI.DisabledScope(result?.success != true || string.IsNullOrWhiteSpace(result.result) ||
                                               value != suggestion.Original))
                if (GUILayout.Button("Apply suggestion"))
                {
                    GUI.FocusControl(null);
                    Write(table, entry, result.result);
                    suggestions.Remove(table);
                }
            if (GUILayout.Button("Dismiss")) suggestions.Remove(table);
        }
    }

    public void PopulateGenericMenu(InspectorProperty property, GenericMenu menu)
    {
        if (mode != 0 || !displayedCollection || displayedEntry == null || Event.current == null) return;
        foreach (var row in translationRects)
        {
            if (!row.Key || !row.Value.Contains(Event.current.mousePosition)) continue;
            var value = (row.Key.GetEntry(displayedEntry.Id) as IStringEntry)?.Value ?? "";
            if (menu.GetItemCount() > 0) menu.AddSeparator("");
            AddTools(menu, displayedCollection, row.Key, displayedEntry, value, row.Value);
            break;
        }
    }

    void AddTools(GenericMenu menu, ResourceTableCollection collection, ResourceTable source, Entry entry, string value, Rect rect)
    {
        void Request(ResourceTable target)
        {
            var suggestion = new Suggestion { Id = entry.Id, Original = (target.GetEntry(entry.Id) as IStringEntry)?.Value ?? "" };
            suggestions[target] = suggestion;
            void Complete(OllamaWrapper.RequestResult result)
            {
                suggestion.Result = result;
                Sirenix.Utilities.Editor.GUIHelper.RequestRepaint();
            }
            var locale = new Locale(source.LocaleIdentifier.Code);
            if (target == source) OllamaWrapper.RequestSpellCheck(value, locale, Complete);
            else OllamaWrapper.RequestTranslation(value, locale, new Locale(target.LocaleIdentifier.Code), Complete);
        }
        var targets = GetPreviewTables(collection).Where(target => target != source).ToArray();
        if (targets.Length == 0 || string.IsNullOrWhiteSpace(value))
            menu.AddDisabledItem(new GUIContent("Translate in other languages"));
        else
            menu.AddItem(new GUIContent("Translate in other languages"), false, () =>
            {
                foreach (var target in targets) Request(target);
            });

        if (string.IsNullOrWhiteSpace(value))
            menu.AddDisabledItem(new GUIContent("Spell Check"));
        else
            menu.AddItem(new GUIContent("Spell Check"), false, () => Request(source));
        AddSnippets(menu, source, entry, value, rect);
    }

    void AddSnippets(GenericMenu menu, ResourceTable table, Entry entry, string value, Rect rect)
    {
        if (Attribute.SnippetsCollections == null || Attribute.SnippetsCollections.Length == 0) return;
        var settings = LocalizationKeyGeneratorSettings.Instance;
        // Unity's IMGUI text area keeps its selection in the active editor.
        var editor = typeof(EditorGUI).GetField("activeEditor", System.Reflection.BindingFlags.NonPublic |
            System.Reflection.BindingFlags.Static)?.GetValue(null) as TextEditor;
        int cursor = value.Length, anchor = cursor;
        if (editor != null && editor.position == rect && editor.text == value)
        {
            cursor = editor.cursorIndex;
            anchor = editor.selectIndex;
        }
        bool firstSnippet = true;
        foreach (var name in Attribute.SnippetsCollections)
        {
            var group = settings.GetSnippetsCollection(name);
            if (group == null) continue;
            var prefix = group.subMenu ? name + "/" : "";
            foreach (var item in group.snippets)
            {
                if (firstSnippet)
                {
                    menu.AddSeparator("");
                    firstSnippet = false;
                }
                var snippet = item.snippet;
                var title = item.displayName;
                menu.AddItem(new GUIContent(prefix + "Paste: " + (string.IsNullOrEmpty(title) ? snippet : title)), false, () =>
                {
                    int start = Math.Min(cursor, anchor), length = Math.Abs(cursor - anchor);
                    var inserted = snippet.Replace("@", value.Substring(start, length));
                    GUI.FocusControl(null);
                    Write(table, entry, value.Remove(start, length).Insert(start, inserted));
                });
            }
        }
    }
}
}
#endif
