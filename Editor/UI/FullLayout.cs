using System;
using Dino.LocalizationKeyGenerator.Editor.Utility;
using Sirenix.OdinInspector.Editor;
using Sirenix.Utilities.Editor;
using UnityEditor;
using UnityEngine;

namespace Dino.LocalizationKeyGenerator.Editor.UI {
    internal class FullLayout : ILayout {
        private readonly InspectorProperty _property;
        private readonly Action<GUIContent> _defaultDrawer;
        private readonly Styles _styles;
        private readonly AutoKeyUi _autoKeyUi;
        private readonly AutoCommentUi _autoCommentUi;
        private bool _visible;
        
        public FullLayout(InspectorProperty property, AutoKeyAttribute key, IStringTableEditor editor,
                          Styles styles, Action<GUIContent> defaultDrawer, AutoCommentUi commentUi = null) {
            _property = property;
            _defaultDrawer = defaultDrawer;
            _styles = styles;

            _autoKeyUi = new AutoKeyUi(property, key, editor, styles);
            _autoCommentUi = commentUi;
        }
        
        public void Draw(GUIContent label) {
            _visible = BeginFoldout(label);
            try {
                if (!_visible) return;
                Update();
                _autoKeyUi.DrawModeSelector(out var mode);
                BeginBox();
                try {
                    if (mode == AutoKeyUiMode.Manual) {
                        _defaultDrawer?.Invoke(GUIContent.none);
                        return;
                    }
                    if (GUI.enabled) {
                        _autoKeyUi.DrawErrors();
                        _autoCommentUi?.DrawErrors();
                    }
                    _autoKeyUi.DrawKeySelector();
                    _autoCommentUi?.DrawComment();
                    _autoKeyUi.DrawText();
                } finally {
                    EndBox();
                }
            } finally {
                EndFoldout();
            }
        }

        public void PopulateGenericMenu(InspectorProperty property, GenericMenu genericMenu) {
            if (_visible) _autoKeyUi.PopulateGenericMenu(genericMenu);
        }

        private void Update() {
            _styles.Update();
            _autoKeyUi?.Update();
            _autoCommentUi?.Update();
        }

        private bool BeginFoldout(GUIContent label) {
            var showLabel = label != null;

            if (showLabel) {
                _property.State.Expanded = SirenixEditorGUI.Foldout(_property.State.Expanded, label);
            }

            var isVisible = _property.State.Expanded || !showLabel;
            return SirenixEditorGUI.BeginFadeGroup(this, isVisible);
        }

        private void EndFoldout() {
            SirenixEditorGUI.EndFadeGroup();
        }

        private void BeginBox() {
            SirenixEditorGUI.BeginBox();
        }

        private void EndBox() {
            SirenixEditorGUI.EndBox();
        }
    }
}
