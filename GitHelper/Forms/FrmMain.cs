namespace GitHelper.Forms;

public partial class FrmMain : Form
{
    #region Variable

    private static bool _showUp2Date;
    private static bool _saved;
    private static int _processedCount, _totalCount;

    #endregion Variable

    #region Init/Load/Close

    public FrmMain()
    {
        InitializeComponent();
    }

    private void FrmMain_FormClosing(object sender, FormClosingEventArgs e)
    {
        if (!string.IsNullOrWhiteSpace(txtLogs.Text))
            SaveLogs();
    }

    #endregion Init/Load/Close

    #region Events

    private void SettingsToolStripMenuItem_Click(object sender, EventArgs e)
    {
        using var settingsForm = new FrmSettings();
        var result = settingsForm.ShowDialog(this);
        if (result == DialogResult.OK)
        {
            WriteOutput("Settings updated.", LogsType.System);
        }
    }

    private void btnRun_Click(object sender, EventArgs e)
    {
        SetControlsEnabled(false);
        var result = MessageBox.Show(@"Press Yes for show UpToDate", Text, MessageBoxButtons.YesNo,
            MessageBoxIcon.Information);

        if (result == DialogResult.Yes)
        {
            _showUp2Date = true;
        }

        backgroundWorker1.RunWorkerAsync();
    }

    private void txtLogs_LinkClicked(object sender, LinkClickedEventArgs e)
    {
        if (!string.IsNullOrWhiteSpace(e.LinkText))
        {
            var url = e.LinkText;
            if (!url.StartsWith("http://") && !url.StartsWith("https://"))
            {
                url = "https://" + url;
            }

            try
            {
                Process.Start(url);
            }
            catch
            {
                url = url.Replace("&", "^&");
                Process.Start(new ProcessStartInfo(url) { UseShellExecute = true });
            }
        }
    }

    #endregion Events

    #region Git Worker

    private void backgroundWorker1_DoWork(object sender, System.ComponentModel.DoWorkEventArgs e)
    {
        var sw = new Stopwatch();
        sw.Start();
        ProcessAllRepositories();
        sw.Stop();

        WriteOutput("================= Done =================", LogsType.System);
        WriteOutput(ToTime(sw.Elapsed), LogsType.System);
        WriteOutput("========================================", LogsType.System);

        backgroundWorker1.CancelAsync();
        SetControlsEnabled(true);
    }

    private void ProcessAllRepositories()
    {
        var repoGroups = GetAllRepositoryGroups();
        _totalCount = repoGroups.Sum(g => g.Repositories.Count);

        foreach (var group in repoGroups)
        {
            var headerShown = false;
            if (_showUp2Date)
            {
                WriteOutput($"================= {group.RootPath} =================", LogsType.Directory);
                headerShown = true;
            }

            foreach (var repoPath in group.Repositories)
            {
                try
                {
                    UpdateProgressTitle();

                    var result = PullRepository(repoPath);
                    if (result == null)
                    {
                        Debug.WriteLine($"[Error] Failed to pull repository: {repoPath}. The repository could not be loaded or an exception occurred during pull operation.");
                        continue;
                    }

                    var remote = result.Repository.Network.Remotes.FirstOrDefault();
                    var remoteUrl = remote?.Url.Replace(".git", "");
                    if (result.MergeResult.Status == MergeStatus.FastForward || (result.MergeResult.Status != MergeStatus.UpToDate || _showUp2Date))
                    {
                        if (!headerShown)
                        {
                            WriteOutput($"================= {group.RootPath} =================", LogsType.Directory);
                            headerShown = true;
                        }
                        WriteOutput(repoPath, LogsType.Path);
                        if (!string.IsNullOrEmpty(remoteUrl))
                            WriteOutput(remoteUrl, LogsType.Url);

                        WriteOutput(result.MergeResult.Status.ToString(), LogsType.Status);
                        if (result.MergeResult.Commit != null)
                            WriteOutput(result.MergeResult.Commit.ToString(), LogsType.Commit);
                        WriteOutput("", LogsType.Empty);
                    }
                    else
                    {
                        Debug.WriteLine(repoPath);
                        Debug.WriteLine(result.MergeResult.Status);
                    }
                }
                catch (Exception ex)
                {
                    WriteOutput($"Error at {repoPath} - In Process {_processedCount}", LogsType.Error);
                    WriteOutput(ex.Message, LogsType.Error);
                    WriteOutput("", LogsType.Error);
                }
            }
        }

        SaveLogs();
    }

    private static Result? PullRepository(string repositoryPath)
    {
        try
        {
            var repo = new Repository(repositoryPath);
            foreach (var submodule in repo.Submodules)
            {
                var subRepoPath = Path.Combine(repo.Info.WorkingDirectory, submodule.Path);
                using var subRepo = new Repository(subRepoPath);
                var allBranches = subRepo.Branches.ToList();
                if (allBranches.Count > 0)
                {
                    var remoteBranch = subRepo.Branches.FirstOrDefault(u => u.IsCurrentRepositoryHead);
                    if (remoteBranch != null)
                        subRepo.Reset(ResetMode.Hard, remoteBranch.Tip);
                }
            }
            var signature = repo.Config.BuildSignature(DateTimeOffset.Now);
            var pullResult = Commands.Pull(repo, signature, new PullOptions());
            return new Result(pullResult, repo);
        }
        catch
        {
            return null;
        }
    }

    #endregion Git Worker

    #region Directory Helper

    public record RepositoryGroup(string RootPath, List<string> Repositories)
    {
        public void Add(string repo)
        {
            Repositories.Add(repo);
        }

        public void AddRange(IEnumerable<string> repos)
        {
            Repositories.AddRange(repos);
        }
    }

    private static List<RepositoryGroup> GetAllRepositoryGroups()
    {
        var groups = new List<RepositoryGroup>();
        foreach (var pathInfo in Program.PathSetting.PathInfo)
        {
            if (!Directory.Exists(pathInfo.Path)) continue;
            groups.Add(CollectRepositories(pathInfo.Path, pathInfo.Depth));
        }
        return groups;
    }

    private static RepositoryGroup CollectRepositories(string rootPath, int depth)
    {
        var group = new RepositoryGroup(rootPath, []);
        foreach (var directory in Directory.EnumerateDirectories(rootPath))
        {
            if (IsIgnoredDirectory(directory))
                continue;

            if (IsGitRepository(directory))
                group.Add(directory);

            if (depth > 0)
            {
                var subGroups = CollectRepositories(directory, depth - 1);
                group.AddRange(subGroups.Repositories);
            }
        }

        return group;
    }

    private static bool IsIgnoredDirectory(string directory)
    {
        foreach (var ignore in Program.PathSetting.IgnoreList)
        {
            switch (ignore.IgnoreType)
            {
                case IgnoreType.Contains:
                    if (directory.Contains(ignore.Name))
                        return true;
                    break;

                case IgnoreType.Equals:
                    var directoryName = Path.GetFileName(Path.GetDirectoryName(directory));
                    if (directoryName != null && directoryName.Equals(ignore.Name))
                        return true;
                    break;

                case IgnoreType.EndsWith:
                    if (directory.EndsWith(ignore.Name))
                        return true;
                    break;
            }
        }
        return false;
    }

    private static bool IsGitRepository(string directory)
    {
        return Directory.Exists(Path.Combine(directory, ".git"));
    }

    #endregion Directory Helper

    #region Utils

    //https://stackoverflow.com/a/4423615
    private static string ToTime(TimeSpan span)
    {
        var day = span.Duration().Days > 0
            ? $"{span.Days:0} day{(span.Days == 1 ? string.Empty : "s")}, "
            : string.Empty;

        var hours = span.Duration().Hours > 0
            ? $"{span.Hours:0} hour{(span.Hours == 1 ? string.Empty : "s")}, "
            : string.Empty;

        var min = span.Duration().Minutes > 0
            ? $"{span.Minutes:0} minute{(span.Minutes == 1 ? string.Empty : "s")}, "
            : string.Empty;

        var sec = span.Duration().Seconds > 0
            ? $"{span.Seconds:0} second{(span.Seconds == 1 ? string.Empty : "s")}"
            : string.Empty;

        //var ms = span.Duration().Milliseconds > 0
        //    ? $"{span.Milliseconds:0} ms{(span.Milliseconds == 1 ? string.Empty : "ms")}"
        //    : string.Empty;

        var formatted = day + hours + min + sec;

        if (formatted.EndsWith(", ")) formatted = formatted[..^2];

        if (string.IsNullOrEmpty(formatted)) formatted = "0 seconds";

        return formatted;
    }

    private void SetControlsEnabled(bool enable)
    {
        Invoke(new MethodInvoker(delegate
        {
            btnRun.Enabled = enable;
            settingsToolStripMenuItem.Enabled = enable;
        }));
    }

    private void UpdateProgressTitle()
    {
        _processedCount++;
        Invoke(new MethodInvoker(() =>
        {
            Text = $@"In process {_processedCount}/{_totalCount}";
        }));
    }

    #endregion Utils

    #region Logs

    private static void AppendText(RichTextBox box, string text, string strColor, Color color)
    {
        box.SelectionStart = box.TextLength;
        box.SelectionLength = 0;
        box.SelectionColor = color;
        box.AppendText(strColor);
        box.SelectionColor = box.ForeColor;
        box.AppendText(text);
        box.ScrollToCaret();
    }

    private void TextToLogs(string str, string strColor, Color color)
    {
        Invoke(new MethodInvoker(delegate
        {
            AppendText(txtLogs, str, strColor, color);
        }));
    }

    private void TextToLogs(string strColor, Color color)
    {
        Invoke(new MethodInvoker(delegate
        {
            AppendText(txtLogs, "", strColor, color);
        }));
    }

    public void WriteOutput(string str, LogsType type)
    {
        switch (type)
        {
            case LogsType.Path:
                TextToLogs(str + Environment.NewLine, "[Path] ", Color.DodgerBlue);
                break;

            case LogsType.Url:
                TextToLogs(str + Environment.NewLine, "[Url] ", Color.DodgerBlue);
                break;

            case LogsType.Directory:
                TextToLogs(str + Environment.NewLine, Color.Orange);
                break;

            case LogsType.Status:
                TextToLogs(str + Environment.NewLine, "[Status] ", Color.DarkSalmon);
                break;

            case LogsType.Commit:
                TextToLogs(str + Environment.NewLine, "[Commit] ", Color.DarkSalmon);
                break;

            case LogsType.System:
                TextToLogs(str + Environment.NewLine, Color.Aqua);
                break;

            case LogsType.Error:

                TextToLogs(str + Environment.NewLine, "[Error] ", Color.Red);
                break;

            case LogsType.Empty:
                TextToLogs(str + Environment.NewLine, "", Color.Gold);
                break;

            default:
                throw new ArgumentOutOfRangeException(nameof(type), type, null);
        }
    }

    public void SaveLogs()
    {
        if (_saved) return;

        var path = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "logs");
        if (!Directory.Exists(path))
        {
            Directory.CreateDirectory(path);
        }

        var date = DateTime.Now.ToString("yyyy-MM-dd");
        var file = Path.Combine(path, date + ".txt");
        for (var i = 0; ; i++)
        {
            if (File.Exists(file))
            {
                file = Path.Combine(path, date + "_" + i + ".txt");
                continue;
            }
            break;
        }
        Invoke(new MethodInvoker(delegate
        {
            File.WriteAllText(file, txtLogs.Text);
        }));

        WriteOutput($"Log saved successfully. \"{file}\"", LogsType.System);
        _saved = true;
    }

    public enum LogsType
    {
        Status,
        Commit,
        Path,
        Url,
        Directory,
        System,
        Empty,
        Error
    }

    #endregion Logs
}