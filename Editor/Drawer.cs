using Dino.LocalizationKeyGenerator.Editor.UI;
using Dino.LocalizationKeyGenerator.Editor.Utility;
using Sirenix.OdinInspector.Editor;
using UnityEditor;
using UnityEngine;
using UnityEngine.Localization;

namespace Dino.LocalizationKeyGenerator.Editor {
    [DrawerPriority(DrawerPriorityLevel.WrapperPriority)]
    internal class Drawer : OdinDrawer,IDefinesGenericMenuItems {
        private ILayout _layout;

        protected override void Initialize() {
            var keyAttr = GetAutoKeyAttribute(Property);
            var styles = new Styles();
#if UNITY_6000_7_OR_NEWER
            if (Property.ValueEntry.TypeOfValue == typeof(Unity.Localization.LocalizedString)) {
                if (Property.Tree.WeakTargets.Count == 1 && Property.Tree.WeakTargets[0] is Object)
                    _layout = new FullLayout(Property, keyAttr, new RuntimeTableEditor(Property), styles, DrawDefaultInspector);
                return;
            }
#endif
            var commentAttr = GetAutoCommentAttribute(Property);
            var editor = new PropertyEditor(Property);
            if (keyAttr == null) {
                _layout = new SimplifiedLayout(Property, commentAttr, editor, styles, DrawDefaultInspector);
                return;
            }

            var commentUi = commentAttr == null ? null : new AutoCommentUi(Property, commentAttr, editor, styles);
            if (commentUi != null) editor.EntryAdded += commentUi.GenerateComment;
            _layout = new FullLayout(Property, keyAttr, editor, styles, DrawDefaultInspector, commentUi);
        }

        public override bool CanDrawProperty(InspectorProperty property) {
#if UNITY_6000_7_OR_NEWER
            if (property.ValueEntry?.TypeOfValue == typeof(Unity.Localization.LocalizedString))
                return GetAutoKeyAttribute(property) != null;
#endif
            return property.ValueEntry?.TypeOfValue == typeof(LocalizedString) 
                   && (GetAutoKeyAttribute(property) != null || GetAutoCommentAttribute(property) != null);
        }

        protected override void DrawPropertyLayout(GUIContent label) {
            if (_layout == null) CallNextDrawer(label);
            else _layout.Draw(label);
        }

        private void DrawDefaultInspector(GUIContent label) {
            CallNextDrawer(label);
        }

        private static AutoKeyAttribute GetAutoKeyAttribute(InspectorProperty property) {
            return property.GetAttribute<AutoKeyAttribute>() ?? property.Parent?.GetAttribute<AutoKeyAttribute>();
        }

        private static AutoCommentAttribute GetAutoCommentAttribute(InspectorProperty property) {
            return property.GetAttribute<AutoCommentAttribute>() ?? property.Parent?.GetAttribute<AutoCommentAttribute>();
        }

        public void PopulateGenericMenu(InspectorProperty property, GenericMenu genericMenu) {
            _layout?.PopulateGenericMenu(property, genericMenu);
        }
    }
}
