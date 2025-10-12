using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Text;
using Cysharp.Threading.Tasks;
using UnityEditor;
using UnityEngine;

namespace MornGit
{
    internal sealed class MornGitCommitterEditorWindow : EditorWindow
    {
        internal sealed class RepositoryInfo
        {
            public string Path { get; set; }
            public string Name { get; set; }
            public string Url { get; set; }
            public string Owner { get; set; }
            public string RepoName { get; set; }
            public MornGitProcess Process { get; set; }
            public string CurrentBranch { get; set; }
        }

        internal sealed class FileChangeInfo
        {
            public string FilePath { get; set; }
            public RepositoryInfo Repository { get; set; }
            public bool IsChecked { get; set; }
            public string Status { get; set; }
        }

        private readonly List<RepositoryInfo> _repositories = new();
        private readonly List<FileChangeInfo> _fileChanges = new();
        private Vector2 _scrollPosition;
        private string _commitMessage = "";
        private string _username = "";
        private string _pat = "";
        private bool _isProcessing;
        private string _progressMessage = "";
        private float _progressValue;

        private const string UsernameKey = "MornGitCommitter_Username";
        private const string PatKey = "MornGitCommitter_PAT";

        [MenuItem("Tools/もぉんコミッター(MornGitCommitterEditorWindow)")]
        private static void Open()
        {
            GetWindow<MornGitCommitterEditorWindow>("もぉんコミッター");
        }

        private void OnEnable()
        {
            LoadCredentials();
        }

        private void LoadCredentials()
        {
            _username = EditorPrefs.GetString(UsernameKey, "");
            _pat = EditorPrefs.GetString(PatKey, "");
        }

        private void SaveCredentials()
        {
            EditorPrefs.SetString(UsernameKey, _username);
            EditorPrefs.SetString(PatKey, _pat);
        }

        private async UniTask InitializeRepositoriesAsync()
        {
            _repositories.Clear();

            var projectPath = Path.GetDirectoryName(Application.dataPath);
            var mainProcess = new MornGitProcess(projectPath);

            var mainRepo = await CreateRepositoryInfoAsync(mainProcess);
            if (mainRepo != null)
            {
                _repositories.Add(mainRepo);
            }

            var submoduleResult = await mainProcess.Async("submodule status");
            if (!string.IsNullOrEmpty(submoduleResult))
            {
                foreach (var line in submoduleResult.Split('\n'))
                {
                    if (string.IsNullOrWhiteSpace(line)) continue;

                    var parts = line.Trim().Split(' ');
                    if (parts.Length < 2) continue;

                    var submoduleRelativePath = parts[1];
                    var submodulePath = Path.Combine(projectPath, submoduleRelativePath);

                    if (Directory.Exists(submodulePath))
                    {
                        var subModuleProcess = new MornGitProcess(submodulePath);
                        var subRepo = await CreateRepositoryInfoAsync(subModuleProcess);
                        if (subRepo != null)
                        {
                            _repositories.Add(subRepo);
                        }
                    }
                }
            }
        }

        private async UniTask<RepositoryInfo> CreateRepositoryInfoAsync(MornGitProcess process)
        {
            try
            {
                var url = await process.Async("remote get-url origin");
                var currentBranch = await process.CurrentBranchAsync();

                var repositoryName = url.Split('/').Last().Replace(".git", "").Trim();

                var ownerAndRepo = ExtractOwnerAndRepo(url);

                return new RepositoryInfo
                {
                    Path = process.Path,
                    Name = repositoryName,
                    Url = url,
                    Owner = ownerAndRepo.owner,
                    RepoName = ownerAndRepo.repo,
                    Process = process,
                    CurrentBranch = currentBranch
                };
            }
            catch (Exception e)
            {
                MornGitUtil.LogError($"Failed to create repository info: {e.Message}");
                return null;
            }
        }

        private (string owner, string repo) ExtractOwnerAndRepo(string url)
        {
            // URL形式: https://github.com/owner/repo.git または git@github.com:owner/repo.git
            var cleanUrl = url.Replace(".git", "").Trim();

            if (cleanUrl.Contains("github.com"))
            {
                var parts = cleanUrl.Split('/');
                if (parts.Length >= 2)
                {
                    var repo = parts[^1];
                    var owner = parts[^2].Split(':').Last();
                    return (owner, repo);
                }
            }

            return ("", "");
        }

        private async UniTask FetchDiffsAsync()
        {
            _isProcessing = true;
            _fileChanges.Clear();

            try
            {
                if (_repositories.Count == 0)
                {
                    _progressMessage = "リポジトリ情報を初期化しています...";
                    _progressValue = 0.1f;
                    Repaint();
                    await InitializeRepositoriesAsync();
                }

                _progressMessage = "差分を取得しています...";
                _progressValue = 0.5f;
                Repaint();

                foreach (var repo in _repositories)
                {
                    var statusResult = await repo.Process.Async("status --porcelain");

                    if (string.IsNullOrWhiteSpace(statusResult)) continue;

                    foreach (var line in statusResult.Split('\n'))
                    {
                        if (string.IsNullOrWhiteSpace(line)) continue;

                        var status = line.Substring(0, 2);
                        var filePath = line.Substring(3).Trim();

                        _fileChanges.Add(new FileChangeInfo
                        {
                            FilePath = filePath,
                            Repository = repo,
                            IsChecked = false,
                            Status = status
                        });
                    }
                }
            }
            catch (Exception e)
            {
                MornGitUtil.LogError($"差分取得エラー: {e.Message}");
            }
            finally
            {
                _isProcessing = false;
                _progressMessage = "";
                _progressValue = 0;
                Repaint();
            }
        }

        private async void CreatePullRequestsAsync()
        {
            if (string.IsNullOrEmpty(_commitMessage))
            {
                EditorUtility.DisplayDialog("エラー", "コミットメッセージを入力してください", "OK");
                return;
            }

            if (string.IsNullOrEmpty(_username) || string.IsNullOrEmpty(_pat))
            {
                EditorUtility.DisplayDialog("エラー", "GitHub Username と Personal Access Token を入力してください", "OK");
                return;
            }

            var selectedFiles = _fileChanges.Where(f => f.IsChecked).ToList();
            if (selectedFiles.Count == 0)
            {
                EditorUtility.DisplayDialog("エラー", "コミットするファイルを選択してください", "OK");
                return;
            }

            var fileCount = selectedFiles.Count;
            var repoCount = selectedFiles.GroupBy(f => f.Repository).Count();
            if (!EditorUtility.DisplayDialog("PR作成確認",
                $"{repoCount}個のリポジトリに対して、{fileCount}個のファイルをコミットし、PRを作成します。\nよろしいですか？",
                "実行", "キャンセル"))
            {
                return;
            }

            _isProcessing = true;

            try
            {
                var groupedByRepo = selectedFiles.GroupBy(f => f.Repository).ToList();
                var totalRepos = groupedByRepo.Count;
                var currentRepo = 0;

                foreach (var group in groupedByRepo)
                {
                    currentRepo++;
                    var repo = group.Key;
                    var files = group.ToList();

                    _progressMessage = $"{repo.Name} ({currentRepo}/{totalRepos})";
                    _progressValue = (float)currentRepo / totalRepos;
                    Repaint();

                    await CreatePullRequestForRepositoryAsync(repo, files);
                }

                _progressMessage = "差分を更新しています...";
                _progressValue = 1.0f;
                Repaint();
                await FetchDiffsAsync();
                _commitMessage = "";

                _progressMessage = "";
                _progressValue = 0;
            }
            catch (Exception e)
            {
                MornGitUtil.LogError($"PR作成エラー: {e.Message}");
                EditorUtility.DisplayDialog("エラー", $"PR作成中にエラーが発生しました:\n{e.Message}", "OK");
            }
            finally
            {
                _isProcessing = false;
                _progressMessage = "";
                _progressValue = 0;
            }
        }

        private async UniTask CreatePullRequestForRepositoryAsync(RepositoryInfo repo, List<FileChangeInfo> files)
        {
            var branchName = $"{DateTime.Now:yyyy_MM_dd_HH_mm_ss_fff}";

            await repo.Process.Async($"checkout -b {branchName}");

            foreach (var file in files)
            {
                await repo.Process.Async($"add \"{file.FilePath}\"");
            }

            await repo.Process.Async($"commit -m \"{_commitMessage}\"");

            var pushUrl = $"https://{_username}:{_pat}@github.com/{repo.Owner}/{repo.RepoName}.git";
            await repo.Process.Async($"push {pushUrl} {branchName}");

            await UniTask.Delay(3000);

            var prUrl = await CreateGitHubPullRequestAsync(repo, branchName);

            if (!string.IsNullOrEmpty(prUrl))
            {
                MornGitUtil.Log($"PR作成成功: {prUrl}");
                Application.OpenURL(prUrl);
            }

            await repo.Process.Async($"checkout {repo.CurrentBranch}");
        }

        private async UniTask<string> CreateGitHubPullRequestAsync(RepositoryInfo repo, string branchName)
        {
            try
            {
                using var client = new HttpClient();
                client.DefaultRequestHeaders.Add("Authorization", $"token {_pat}");
                client.DefaultRequestHeaders.Add("User-Agent", "MornGitCommitter");
                client.DefaultRequestHeaders.Add("Accept", "application/vnd.github.v3+json");

                var escapedTitle = EscapeJsonString(_commitMessage);
                var escapedBody = EscapeJsonString($"Auto-generated PR from MornGitCommitter\n\n{_commitMessage}");
                var json = $"{{\"title\":\"{escapedTitle}\",\"head\":\"{branchName}\",\"base\":\"{repo.CurrentBranch}\",\"body\":\"{escapedBody}\"}}";

                var apiUrl = $"https://api.github.com/repos/{repo.Owner}/{repo.RepoName}/pulls";
                var content = new StringContent(json, Encoding.UTF8, "application/json");
                var response = await client.PostAsync(apiUrl, content);

                if (response.IsSuccessStatusCode)
                {
                    var responseBody = await response.Content.ReadAsStringAsync();
                    var prData = JsonUtility.FromJson<GitHubPullRequestResponse>(responseBody);
                    return prData.html_url;
                }

                var errorBody = await response.Content.ReadAsStringAsync();
                MornGitUtil.LogError($"PR作成失敗: {response.StatusCode} - {errorBody}");
                return "";
            }
            catch (Exception e)
            {
                MornGitUtil.LogError($"GitHub API呼び出しエラー: {e.Message}");
                return "";
            }
        }

        private string EscapeJsonString(string value)
        {
            if (string.IsNullOrEmpty(value)) return value;

            return value
                .Replace("\\", "\\\\")
                .Replace("\"", "\\\"")
                .Replace("\n", "\\n")
                .Replace("\r", "\\r")
                .Replace("\t", "\\t");
        }

        [Serializable]
        private class GitHubPullRequestResponse
        {
            public string html_url;
        }

        private async void UpdateToLatestAsync()
        {
            if (string.IsNullOrEmpty(_username) || string.IsNullOrEmpty(_pat))
            {
                EditorUtility.DisplayDialog("エラー", "GitHub Username と Personal Access Token を入力してください", "OK");
                return;
            }

            if (_repositories.Count == 0)
            {
                await InitializeRepositoriesAsync();
            }

            if (_repositories.Count == 0) return;

            if (!EditorUtility.DisplayDialog("最新を取得",
                "現在の変更はすべてStashに保存されます。\n最新の状態に更新しますか？",
                "実行", "キャンセル"))
            {
                return;
            }

            _isProcessing = true;

            try
            {
                var mainRepo = _repositories[0];

                _progressMessage = "変更をStashに保存しています...";
                _progressValue = 0.2f;
                Repaint();
                await mainRepo.Process.Async("stash push -u -m \"Auto-stash by MornGitCommitter\"");

                _progressMessage = "最新のコミットを取得しています...";
                _progressValue = 0.5f;
                Repaint();
                await mainRepo.Process.Async("pull");

                _progressMessage = "サブモジュールを更新しています...";
                _progressValue = 0.8f;
                Repaint();
                await mainRepo.Process.Async("submodule update --init --recursive");

                _progressMessage = "リポジトリ情報を更新しています...";
                _progressValue = 0.9f;
                Repaint();
                await InitializeRepositoriesAsync();

                _progressMessage = "";
                _progressValue = 0;
                MornGitUtil.Log("最新取得完了");
                EditorUtility.DisplayDialog("完了", "最新の状態に更新しました", "OK");
            }
            catch (Exception e)
            {
                MornGitUtil.LogError($"最新取得エラー: {e.Message}");
                EditorUtility.DisplayDialog("エラー", $"最新取得中にエラーが発生しました:\n{e.Message}", "OK");
            }
            finally
            {
                _isProcessing = false;
                _progressMessage = "";
                _progressValue = 0;
            }
        }

        private void OnGUI()
        {
            if (_isProcessing)
            {
                DrawProgressSection();
            }
            else
            {
                using (var scroll = new GUILayout.ScrollViewScope(_scrollPosition))
                {
                    DrawCredentialsSection();
                    DrawUpdateToLatestButton();
                    DrawFetchDiffsButton();
                    DrawFileChangesSection();
                    DrawCommitMessageSection();
                    DrawCreatePRButton();

                    _scrollPosition = scroll.scrollPosition;
                }
            }
        }

        private void DrawProgressSection()
        {
            GUILayout.FlexibleSpace();

            MornGitUtil.Box(() =>
            {
                GUILayout.Label(_progressMessage, new GUIStyle(EditorStyles.boldLabel) { fontSize = 16, alignment = TextAnchor.MiddleCenter });
                GUILayout.Space(20);

                var rect = GUILayoutUtility.GetRect(position.width - 40, 30);
                EditorGUI.ProgressBar(rect, _progressValue, $"{(_progressValue * 100):F0}%");

                GUILayout.Space(20);

                MornGitUtil.Color(Color.red, () =>
                {
                    if (GUILayout.Button("強制的に画面を更新する", GUILayout.Height(40)))
                    {
                        ForceStop();
                    }
                });
            });

            GUILayout.FlexibleSpace();
        }

        private void ForceStop()
        {
            _isProcessing = false;
            _progressMessage = "";
            _progressValue = 0;
            MornGitUtil.LogWarning("処理を強制停止しました");
        }

        private void DrawCredentialsSection()
        {
            MornGitUtil.Box(() =>
            {
                GUILayout.Label("GitHub認証情報", EditorStyles.boldLabel);
                MornGitUtil.Indent(() =>
                {
                    MornGitUtil.H(() =>
                    {
                        GUILayout.Label("Username:", GUILayout.Width(100));
                        var newUsername = EditorGUILayout.TextField(_username);
                        if (newUsername != _username)
                        {
                            _username = newUsername;
                            SaveCredentials();
                        }
                    });

                    MornGitUtil.H(() =>
                    {
                        GUILayout.Label("PAT:", GUILayout.Width(100));
                        var newPat = EditorGUILayout.PasswordField(_pat);
                        if (newPat != _pat)
                        {
                            _pat = newPat;
                            SaveCredentials();
                        }
                    });
                });
            });
        }

        private void DrawUpdateToLatestButton()
        {
            MornGitUtil.Box(() =>
            {
                var hasCredentials = !string.IsNullOrEmpty(_username) && !string.IsNullOrEmpty(_pat);
                MornGitUtil.EnableColor(hasCredentials && !_isProcessing, Color.cyan, () =>
                {
                    if (GUILayout.Button("最新を取得", GUILayout.Height(40)))
                    {
                        UpdateToLatestAsync();
                    }
                });
            });
        }

        private void DrawFetchDiffsButton()
        {
            MornGitUtil.Box(() =>
            {
                MornGitUtil.Enable(!_isProcessing, () =>
                {
                    if (GUILayout.Button("差分を取得", GUILayout.Height(40)))
                    {
                        FetchDiffsAsync().Forget();
                    }
                });
            });
        }

        private void DrawCommitMessageSection()
        {
            if (_fileChanges.Count == 0) return;

            MornGitUtil.Box(() =>
            {
                GUILayout.Label("コミットメッセージ", EditorStyles.boldLabel);
                _commitMessage = EditorGUILayout.TextArea(_commitMessage, GUILayout.Height(60));
            });
        }

        private void DrawCreatePRButton()
        {
            if (_fileChanges.Count == 0) return;

            MornGitUtil.Box(() =>
            {
                var hasCredentials = !string.IsNullOrEmpty(_username) && !string.IsNullOrEmpty(_pat);
                var hasSelectedFiles = _fileChanges.Any(f => f.IsChecked);
                var hasCommitMessage = !string.IsNullOrEmpty(_commitMessage);
                var canCreatePR = hasCredentials && hasSelectedFiles && hasCommitMessage && !_isProcessing;

                MornGitUtil.EnableColor(canCreatePR, Color.green, () =>
                {
                    if (GUILayout.Button("PRを作成！", GUILayout.Height(50)))
                    {
                        CreatePullRequestsAsync();
                    }
                });

                if (_isProcessing)
                {
                    GUILayout.Label("処理中...", EditorStyles.helpBox);
                }
            });
        }

        private void DrawFileChangesSection()
        {
            if (_fileChanges.Count == 0)
            {
                MornGitUtil.Box(() =>
                {
                    GUILayout.Label("差分がありません。「差分を取得」ボタンを押してください。", EditorStyles.helpBox);
                });
                return;
            }

            MornGitUtil.Box(() =>
            {
                if (GUILayout.Button("TreeViewで選択", GUILayout.Height(30)))
                {
                    MornGitFileTreeViewWindow.Open(_fileChanges, updatedFiles =>
                    {
                        Repaint();
                    });
                }
            });

            var groupedByRepo = _fileChanges.GroupBy(f => f.Repository);

            foreach (var group in groupedByRepo)
            {
                DrawRepositorySection(group.Key, group.ToList());
            }
        }

        private void DrawRepositorySection(RepositoryInfo repo, List<FileChangeInfo> files)
        {
            MornGitUtil.Box(() =>
            {
                GUILayout.Label($"📁 {repo.Name} ({repo.CurrentBranch})", new GUIStyle(EditorStyles.boldLabel) { fontSize = 14 });

                MornGitUtil.Indent(() =>
                {
                    MornGitUtil.H(() =>
                    {
                        if (GUILayout.Button("全選択", GUILayout.Width(80)))
                        {
                            files.ForEach(f => f.IsChecked = true);
                        }

                        if (GUILayout.Button("全解除", GUILayout.Width(80)))
                        {
                            files.ForEach(f => f.IsChecked = false);
                        }
                    });

                    foreach (var file in files)
                    {
                        DrawFileChangeItem(file);
                    }
                });
            });

            GUILayout.Space(5);
        }

        private void DrawFileChangeItem(FileChangeInfo file)
        {
            MornGitUtil.H(() =>
            {
                file.IsChecked = EditorGUILayout.Toggle(file.IsChecked, GUILayout.Width(20));

                var statusColor = GetStatusColor(file.Status);
                MornGitUtil.Color(statusColor, () =>
                {
                    GUILayout.Label($"[{file.Status.Trim()}]", GUILayout.Width(40));
                });

                GUILayout.Label(file.FilePath);
            });
        }

        private Color GetStatusColor(string status)
        {
            var trimmedStatus = status.Trim();
            if (trimmedStatus.Contains("M")) return Color.yellow;
            if (trimmedStatus.Contains("A")) return Color.green;
            if (trimmedStatus.Contains("D")) return Color.red;
            if (trimmedStatus.Contains("?")) return Color.cyan;
            return Color.white;
        }
    }
}
