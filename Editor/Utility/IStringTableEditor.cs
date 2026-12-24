using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Localization;

namespace Dino.LocalizationKeyGenerator.Editor.Utility {
    internal interface IStringTableEditor {
        IReadOnlyList<Object> Collections { get; }
        Object Collection { get; }
        IReadOnlyList<LocaleIdentifier> PreviewLocales { get; }
        string EntryKey { get; }
        string GetCollectionName(Object collection);
        void SetCollection(Object collection);
        void OpenCollection(Object collection);
        bool ContainsKey(string key);
        bool IsSmart { get; }
        void SetSmart(bool value);
        string GetText(LocaleIdentifier locale);
        void SetText(LocaleIdentifier locale, string key, string value);
        void CreateEntry(string key);
        void AssignEntry(string key);
        void RenameEntry(string key);
        void DuplicateEntry(string key);
        void RemoveEntry();
    }
}
