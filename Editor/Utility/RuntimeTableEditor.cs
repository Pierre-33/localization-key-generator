#if UNITY_6000_7_OR_NEWER
using System;
using System.Collections.Generic;
using System.Linq;
using Dino.LocalizationKeyGenerator.Editor.Settings;
using Sirenix.OdinInspector;
using Sirenix.OdinInspector.Editor;
using Unity.Localization;
using Unity.Localization.Editor;
using UnityEditor;
using UnityEngine;
using Locale = UnityEngine.Localization.LocaleIdentifier;
using Object = UnityEngine.Object;

namespace Dino.LocalizationKeyGenerator.Editor.Utility {
    internal sealed class RuntimeTableEditor : IStringTableEditor {
        private readonly InspectorProperty _property;

        public RuntimeTableEditor(InspectorProperty property) {
            _property = property;
        }

        private LocalizedString Text => (LocalizedString)_property.ValueEntry.WeakSmartValue;
        private ResourceTableCollection CurrentCollection => LocalizationEditorSettings.GetCollection(Text?.TableReference ?? default);
        private SharedTableData.SharedTableEntry Entry {
            get {
                var shared = CurrentCollection?.SharedData;
                var reference = Text?.TableEntryReference ?? default;
                return reference.KeyId != 0 ? shared?.GetEntry(reference.KeyId)
                    : string.IsNullOrEmpty(reference.Key) ? null : shared?.GetEntry(reference.Key);
            }
        }

        public IReadOnlyList<Object> Collections => LocalizationEditorSettings.GetCollections();
        public Object Collection => CurrentCollection;
        public string EntryKey => Entry?.Key;
        public bool IsSmart => Entry?.IsSmart == true;

        public IReadOnlyList<Locale> PreviewLocales {
            get {
                var tables = CurrentCollection?.Tables;
                if (tables == null) return Array.Empty<Locale>();
                var configured = LocalizationKeyGeneratorSettings.Instance.PreviewLocales;
                return configured.Count == 0
                    ? tables.Select(table => new Locale(table.LocaleIdentifier.Code)).OrderBy(locale => locale.Code).ToArray()
                    : configured.Where(locale => tables.Any(table => table.LocaleIdentifier.Code == locale.Code)).Distinct().ToArray();
            }
        }

        public string GetCollectionName(Object collection) => ((ResourceTableCollection)collection).TableCollectionName;
        public void OpenCollection(Object collection) => AssetDatabase.OpenAsset(collection);
        public bool ContainsKey(string key) => CurrentCollection?.SharedData.GetEntry(key) != null;
        public void SetCollection(Object collection) => SetReference((ResourceTableCollection)collection, default);
        public string GetText(Locale locale) => (GetTable(locale)?.GetEntry(Entry?.Id ?? 0) as IStringEntry)?.Value;

        public void SetSmart(bool value) {
            var shared = CurrentCollection.SharedData;
            UnityEditor.Undo.RecordObject(shared, "Toggle Smart String");
            Entry.IsSmart = value;
            EditorUtility.SetDirty(shared);
        }

        public void SetText(Locale locale, string key, string value) {
            if (Entry == null) CreateEntry(key);
            var table = GetTable(locale);
            var entry = Entry;
            UnityEditor.Undo.RecordObject(table, "Edit translation");
            if (table.GetEntry(entry.Id) is StringEntry existing) existing.Value = value;
            else table.AddStringEntry(entry.Key, value);
            EditorUtility.SetDirty(table);
        }

        public void CreateEntry(string key) => AddEntry(key, null);
        public void DuplicateEntry(string key) => AddEntry(key, Entry);

        private void AddEntry(string key, SharedTableData.SharedTableEntry source) {
            var collection = CurrentCollection;
            RecordTables(collection, "Create localization key");
            var entry = collection.SharedData.AddKey(key);
            entry.IsSmart = source?.IsSmart ?? false;
            foreach (var table in collection.Tables) {
                var value = source == null ? "" : (table.GetEntry(source.Id) as IStringEntry)?.Value ?? "";
                table.AddStringEntry(entry.Key, value);
            }
            SetReference(collection, entry.Id);
        }

        public void AssignEntry(string key) {
            var collection = CurrentCollection;
            SetReference(collection, key == null ? default(TableEntryReference) : collection.SharedData.GetEntry(key).Id);
        }

        public void RenameEntry(string key) {
            var collection = CurrentCollection;
            var entry = Entry;
            if (entry.Key == key) return;
            UnityEditor.Undo.RecordObject(collection.SharedData, "Rename localization key");
            if (collection.SharedData.RenameKey(entry.Id, key)) {
                EditorUtility.SetDirty(collection.SharedData);
                SetReference(collection, entry.Id);
            }
        }

        public void RemoveEntry() {
            var collection = CurrentCollection;
            var entry = Entry;
            if (!EditorUtility.DisplayDialog("Delete localization key",
                $"Delete {entry.Key} in all languages? Other references to this key will break.", "Delete", "Cancel")) return;
            RecordTables(collection, "Delete localization key");
            foreach (var table in collection.Tables) table.RemoveEntry(entry.Id);
            collection.SharedData.RemoveKey(entry.Key);
            SetReference(collection, default);
        }

        private ResourceTable GetTable(Locale locale) => CurrentCollection?.Tables
            .FirstOrDefault(table => table.LocaleIdentifier.Code == locale.Code);

        private void SetReference(ResourceTableCollection collection, TableEntryReference entry) {
            var owner = (Object)_property.Tree.WeakTargets[0];
            UnityEditor.Undo.RecordObject(owner, "Assign localization key");
            var current = Text;
            // Replace the value for Odin change tracking while preserving serialized local variables.
            var text = current == null ? new LocalizedString() : JsonUtility.FromJson<LocalizedString>(JsonUtility.ToJson(current));
            text.SetReference(collection ? TableReference.FromGuid(collection.SharedData.TableCollectionNameGuid) : default, entry);
            _property.ValueEntry.WeakSmartValue = text;
            _property.Tree.ApplyChanges();
            if (PrefabUtility.IsPartOfPrefabInstance(owner)) PrefabUtility.RecordPrefabInstancePropertyModifications(owner);
            EditorUtility.SetDirty(owner);
        }

        private static void RecordTables(ResourceTableCollection collection, string action) {
            var assets = collection.Tables.Cast<Object>().Append(collection.SharedData).ToArray();
            UnityEditor.Undo.RegisterCompleteObjectUndo(assets, action);
            foreach (var asset in assets) EditorUtility.SetDirty(asset);
        }
    }

    // Unity exposes a table GUID as a single value; Odin cannot read its internal data children.
    internal sealed class LocalizationTableGuidPropertyProcessor : OdinPropertyProcessor<GUID> {
        public override bool CanProcessForProperty(InspectorProperty property)
            => property.Name == "m_TableCollectionNameGuid" &&
               property.Parent?.ValueEntry?.TypeOfValue == typeof(TableReference);

        public override void ProcessMemberProperties(List<InspectorPropertyInfo> properties) => properties.Clear();
    }

    // The native LocalizedString drawer implements UI Toolkit only.
    internal sealed class RuntimeLocalizedStringAttributeProcessor : OdinAttributeProcessor<LocalizedString> {
        public override void ProcessSelfAttributes(InspectorProperty property, List<Attribute> attributes) {
            if (!attributes.OfType<DrawWithVisualElementsAttribute>().Any())
                attributes.Add(new DrawWithVisualElementsAttribute());
        }
    }
}
#endif
