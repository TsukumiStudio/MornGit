using System;
using System.Collections.Generic;
using System.Linq;
using UnityEditor;
using UnityEditor.IMGUI.Controls;
using UnityEngine;

namespace MornGit
{
    internal sealed class MornGitFileTreeViewWindow : EditorWindow
    {
        private FileTreeView _treeView;
        private TreeViewState<int> _treeViewState;
        private List<MornGitCommitterEditorWindow.FileChangeInfo> _fileChanges;
        private Action<List<MornGitCommitterEditorWindow.FileChangeInfo>> _onApply;

        public static void Open(List<MornGitCommitterEditorWindow.FileChangeInfo> fileChanges, Action<List<MornGitCommitterEditorWindow.FileChangeInfo>> onApply)
        {
            var window = GetWindow<MornGitFileTreeViewWindow>("ファイル選択");
            window.minSize = new Vector2(400, 300);
            window._fileChanges = fileChanges;
            window._onApply = onApply;
            window.InitTreeView();
        }

        private void InitTreeView()
        {
            if (_treeViewState == null)
            {
                _treeViewState = new TreeViewState<int>();
            }

            _treeView = new FileTreeView(_treeViewState, _fileChanges);
        }

        private void OnGUI()
        {
            if (_treeView == null)
            {
                InitTreeView();
            }

            MornGitUtil.Box(() =>
            {
                MornGitUtil.H(() =>
                {
                    if (GUILayout.Button("全て開く", GUILayout.Height(25)))
                    {
                        _treeView?.ExpandAll();
                    }

                    if (GUILayout.Button("全て閉じる", GUILayout.Height(25)))
                    {
                        _treeView?.CollapseAll();
                    }
                });
            });

            var treeViewRect = new Rect(0, 35, position.width, position.height - 85);
            _treeView?.OnGUI(treeViewRect);

            GUILayout.FlexibleSpace();

            MornGitUtil.Box(() =>
            {
                if (GUILayout.Button("選択を反映する", GUILayout.Height(40)))
                {
                    ApplySelection();
                }
            });
        }

        private void ApplySelection()
        {
            _treeView.ApplySelectionToFileChanges();
            _onApply?.Invoke(_fileChanges);
            Close();
        }
    }

    internal sealed class FileTreeView : TreeView<int>
    {
        private readonly List<MornGitCommitterEditorWindow.FileChangeInfo> _fileChanges;
        private readonly Dictionary<int, FileTreeViewItem> _itemDict = new();

        public FileTreeView(TreeViewState<int> state, List<MornGitCommitterEditorWindow.FileChangeInfo> fileChanges) : base(state)
        {
            _fileChanges = fileChanges;
            showBorder = true;
            showAlternatingRowBackgrounds = true;
            extraSpaceBeforeIconAndLabel = 18;
            Reload();
        }

        protected override TreeViewItem<int> BuildRoot()
        {
            _itemDict.Clear();
            var root = new TreeViewItem<int> { id = 0, depth = -1, displayName = "Root" };
            var allItems = new List<TreeViewItem<int>>();
            var idCounter = 1;

            var groupedByRepo = _fileChanges.GroupBy(f => f.Repository);

            foreach (var repoGroup in groupedByRepo)
            {
                var repoItem = new FileTreeViewItem
                {
                    id = idCounter++,
                    depth = 0,
                    displayName = $"📁 {repoGroup.Key.Name}",
                    IsChecked = false,
                    FileChange = null
                };
                _itemDict[repoItem.id] = repoItem;
                allItems.Add(repoItem);

                var folderDict = new Dictionary<string, FileTreeViewItem>();

                foreach (var fileChange in repoGroup)
                {
                    var pathParts = fileChange.FilePath.Split('/', '\\');
                    var currentPath = "";
                    TreeViewItem<int> parentItem = repoItem;

                    for (var i = 0; i < pathParts.Length; i++)
                    {
                        var part = pathParts[i];
                        var isLastPart = i == pathParts.Length - 1;
                        currentPath = string.IsNullOrEmpty(currentPath) ? part : $"{currentPath}/{part}";
                        var folderKey = $"{repoGroup.Key.Name}/{currentPath}";

                        if (isLastPart)
                        {
                            var fileItem = new FileTreeViewItem
                            {
                                id = idCounter++,
                                depth = parentItem.depth + 1,
                                displayName = part,
                                IsChecked = fileChange.IsChecked,
                                FileChange = fileChange
                            };
                            _itemDict[fileItem.id] = fileItem;
                            allItems.Add(fileItem);
                        }
                        else
                        {
                            if (!folderDict.ContainsKey(folderKey))
                            {
                                var folderItem = new FileTreeViewItem
                                {
                                    id = idCounter++,
                                    depth = parentItem.depth + 1,
                                    displayName = part,
                                    IsChecked = false,
                                    FileChange = null
                                };
                                _itemDict[folderItem.id] = folderItem;
                                folderDict[folderKey] = folderItem;
                                allItems.Add(folderItem);
                            }

                            parentItem = folderDict[folderKey];
                        }
                    }
                }
            }

            SetupParentsAndChildrenFromDepths(root, allItems);
            UpdateParentCheckStates(root);
            return root;
        }

        private void UpdateParentCheckStates(TreeViewItem<int> item)
        {
            if (!item.hasChildren) return;

            foreach (var child in item.children)
            {
                UpdateParentCheckStates(child);
            }

            if (item is FileTreeViewItem treeItem && item.hasChildren)
            {
                var childItems = item.children.Cast<FileTreeViewItem>().ToList();
                if (childItems.Any() && childItems.All(c => c.IsChecked))
                {
                    treeItem.IsChecked = true;
                }
            }
        }

        protected override void RowGUI(RowGUIArgs args)
        {
            base.RowGUI(args);

            if (args.item is FileTreeViewItem treeItem)
            {
                var indent = GetContentIndent(args.item);
                var toggleRect = new Rect(args.rowRect.x + indent, args.rowRect.y, 16, args.rowRect.height);

                var newChecked = EditorGUI.Toggle(toggleRect, treeItem.IsChecked);
                if (newChecked != treeItem.IsChecked)
                {
                    treeItem.IsChecked = newChecked;
                    OnItemCheckedChanged(treeItem);
                }
            }
        }

        private void OnItemCheckedChanged(FileTreeViewItem item)
        {
            SetChildrenChecked(item, item.IsChecked);
            UpdateParentChecked(item);
            Repaint();
        }

        private void SetChildrenChecked(FileTreeViewItem item, bool isChecked)
        {
            if (item.FileChange != null)
            {
                item.FileChange.IsChecked = isChecked;
            }

            if (!item.hasChildren) return;

            foreach (var child in item.children.Cast<FileTreeViewItem>())
            {
                child.IsChecked = isChecked;
                SetChildrenChecked(child, isChecked);
            }
        }

        private void UpdateParentChecked(FileTreeViewItem item)
        {
            if (item.parent == null || item.parent.id == 0) return;

            var parentItem = item.parent as FileTreeViewItem;
            if (parentItem == null) return;

            var siblings = parentItem.children.Cast<FileTreeViewItem>().ToList();
            parentItem.IsChecked = siblings.Any() && siblings.All(s => s.IsChecked);

            UpdateParentChecked(parentItem);
        }

        public void ApplySelectionToFileChanges()
        {
            foreach (var kvp in _itemDict)
            {
                var treeItem = kvp.Value;
                if (treeItem.FileChange != null)
                {
                    treeItem.FileChange.IsChecked = treeItem.IsChecked;
                }
            }
        }
    }

    internal sealed class FileTreeViewItem : TreeViewItem<int>
    {
        public bool IsChecked { get; set; }
        public MornGitCommitterEditorWindow.FileChangeInfo FileChange { get; set; }
    }
}
