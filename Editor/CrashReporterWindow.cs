using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using UnityEditor;
using UnityEditor.UIElements;
using UnityEngine;
using UnityEngine.UIElements;

namespace CrashReporting.Editor
{
    /// <summary>
    /// Shows the session as it is written, the reports that come out of it and the options in use. Outside play mode it
    /// shows the last run. It changes nothing: options are set in code, where the game calls <see cref="CrashReporter.Start"/>.
    /// </summary>
    internal sealed class CrashReporterWindow : EditorWindow
    {
        private const long RefreshMilliseconds = 250;
        private const int RowHeight = 20;
        private const int ReportsTab = 1;

        private static readonly Color ErrorColor = new(0.95f, 0.45f, 0.4f);

        [SerializeField] private string _search = string.Empty;
        [SerializeField] private bool _follow = true;

        private readonly List<KeyValuePair<string, string>> _context = new();
        private readonly List<SessionEvent> _events = new();
        private readonly List<CrashReport> _reports = new();

        private SessionRecord _session;
        private int _version = -1;
        private int _sentCount = -1;
        private bool _wasLive;

        private TabView _tabs;
        private Label _status;
        private ToolbarMenu _test;
        private MultiColumnListView _contextList;
        private MultiColumnListView _eventList;
        private ListView _reportList;
        private Label _reportLength;
        private TextField _reportText;
        private ScrollView _options;

        // The reporter keeps its session after play mode ends, until scripts reload
        private static bool IsLive => EditorApplication.isPlaying && CrashReporter.IsRunning;

        [MenuItem("Tools/DevDude/Crash Reporter")]
        private static void Open()
        {
            var window = GetWindow<CrashReporterWindow>("Crash Reporter");
            window.minSize = new Vector2(520, 280);
        }

        private void CreateGUI()
        {
            rootVisualElement.Add(CreateToolbar());

            _tabs = new TabView { style = { flexGrow = 1 } };
            _tabs.contentContainer.style.flexGrow = 1;
            _tabs.Add(CreateTab("Live", CreateLive()));
            _tabs.Add(CreateTab("Reports", CreateReports()));
            _tabs.Add(CreateTab("Options", _options = new ScrollView { style = { paddingLeft = 6, paddingTop = 6, paddingRight = 6 } }));
            _tabs.activeTabChanged += (_, _) => ShowReports();
            rootVisualElement.Add(_tabs);

            _version = -1;
            rootVisualElement.schedule.Execute(Refresh).Every(RefreshMilliseconds);
            Refresh();
        }

        private VisualElement CreateToolbar()
        {
            var toolbar = new Toolbar();
            _status = new Label { style = { flexGrow = 1, unityTextAlign = TextAnchor.MiddleLeft, paddingLeft = 4, overflow = Overflow.Hidden } };
            toolbar.Add(_status);

            var search = new ToolbarSearchField { value = _search, style = { width = 180, flexShrink = 1 }, tooltip = "Filters the events" };
            search.RegisterValueChangedCallback(change =>
            {
                _search = change.newValue;
                ShowEvents();
            });
            toolbar.Add(search);

            var follow = new ToolbarToggle { text = "Follow", value = _follow, tooltip = "Keeps the newest event in view" };
            follow.RegisterValueChangedCallback(change =>
            {
                _follow = change.newValue;
                ShowEvents();
            });
            toolbar.Add(follow);

            _test = new ToolbarMenu { text = "Test", tooltip = "Play mode only. Crashes and freezes need a device: see CrashTests." };
            _test.menu.AppendAction("Problem Report", _ => CrashReporter.ReportProblem("Test from the Crash Reporter window"));
            _test.menu.AppendAction("C# Exception", _ => CrashTests.Exception());
            toolbar.Add(_test);

            toolbar.Add(new ToolbarButton(OpenFolder) { text = "Folder", tooltip = "The session log and unsent reports" });
            return toolbar;
        }

        private static Tab CreateTab(string title, VisualElement content)
        {
            var tab = new Tab(title) { style = { flexGrow = 1 } };
            tab.contentContainer.style.flexGrow = 1;
            content.style.flexGrow = 1;
            tab.Add(content);
            return tab;
        }

        private VisualElement CreateLive()
        {
            _contextList = CreateTable(_context,
                ("Context", 90, false, index => _context[index].Key, null),
                ("Value", 200, true, index => _context[index].Value, null));

            _eventList = CreateTable(_events,
                ("Time", 75, false, index => ToClock(_events[index].Time), null),
                ("Event", 130, false, index => _events[index].Category, index => _events[index].Category == "error"),
                ("Text", 300, true, index => _events[index].Text, index => _events[index].Category == "error"));

            var split = new TwoPaneSplitView(0, 300, TwoPaneSplitViewOrientation.Horizontal);
            split.Add(_contextList);
            split.Add(_eventList);
            return split;
        }

        private static MultiColumnListView CreateTable(System.Collections.IList items, params (string Title, float Width, bool Stretch, Func<int, string> Text, Func<int, bool> IsError)[] columns)
        {
            var list = new MultiColumnListView
            {
                itemsSource = items,
                fixedItemHeight = RowHeight,
                selectionType = SelectionType.None,
                showAlternatingRowBackgrounds = AlternatingRowBackground.ContentOnly,
                style = { minWidth = 150 },
            };

            foreach (var column in columns)
            {
                list.columns.Add(new Column
                {
                    title = column.Title,
                    width = column.Width,
                    stretchable = column.Stretch,
                    makeCell = () => new Label { style = { flexGrow = 1, unityTextAlign = TextAnchor.MiddleLeft, paddingLeft = 4, overflow = Overflow.Hidden, textOverflow = TextOverflow.Ellipsis } },
                    bindCell = (cell, index) =>
                    {
                        // Texts come from the game: no rich text, one line per row
                        var label = (Label)cell;
                        var text = column.Text(index);
                        label.enableRichText = false;
                        label.text = text.Replace('\n', ' ');
                        label.tooltip = text;
                        label.style.color = column.IsError != null && column.IsError(index) ? ErrorColor : new StyleColor(StyleKeyword.Null);
                    },
                });
            }

            return list;
        }

        private VisualElement CreateReports()
        {
            _reportList = new ListView(_reports, RowHeight, () => new Label { enableRichText = false, style = { unityTextAlign = TextAnchor.MiddleLeft, paddingLeft = 4 } }, (row, index) =>
            {
                ((Label)row).text = index == 0 ? "Preview: a problem reported now" : _reports[index].Title;
                row.tooltip = _reports[index].Title;
            }) { style = { minWidth = 150 } };
            _reportList.selectionChanged += _ => ShowReport();

            _reportLength = new Label { style = { flexGrow = 1, unityTextAlign = TextAnchor.MiddleLeft, paddingLeft = 4 } };
            var header = new Toolbar();
            header.Add(_reportLength);
            header.Add(new ToolbarButton(() => EditorGUIUtility.systemCopyBuffer = _reportText.value) { text = "Copy" });

            _reportText = new TextField { multiline = true, isReadOnly = true, verticalScrollerVisibility = ScrollerVisibility.Auto, style = { flexGrow = 1, flexShrink = 1, whiteSpace = WhiteSpace.Normal } };

            var right = new VisualElement { style = { flexGrow = 1, minWidth = 200 } };
            right.Add(header);
            right.Add(_reportText);

            var split = new TwoPaneSplitView(0, 300, TwoPaneSplitViewOrientation.Horizontal);
            split.Add(_reportList);
            split.Add(right);
            return split;
        }

        private void Refresh()
        {
            var isLive = IsLive;
            var version = CrashReporter.SessionVersion;
            var sentCount = CrashReporter.SentReports.Count;

            if (isLive == _wasLive && version == _version && sentCount == _sentCount)
                return;

            _wasLive = isLive;
            _version = version;
            _sentCount = sentCount;
            _session = CrashReporter.GetSession() ?? SessionLog.ReadLatest(CrashReporter.DefaultDirectory);

            _test.SetEnabled(isLive);
            _status.text = GetStatus(isLive);

            _context.Clear();

            if (_session != null)
                _context.AddRange(_session.Context);

            _contextList.RefreshItems();
            ShowEvents();
            ShowReports();
            ShowOptions();
        }

        private string GetStatus(bool isLive)
        {
            if (isLive)
                return "Recording";

            if (_session == null)
                return EditorApplication.isPlaying ? "Not started: the game hasn't called CrashReporter.Start" : "No run yet: enter play mode";

            return $"Last run, {DateTimeOffset.FromUnixTimeMilliseconds(_session.StartedAt).ToLocalTime():yyyy-MM-dd HH:mm}";
        }

        private void ShowEvents()
        {
            _events.Clear();

            if (_session != null)
                _events.AddRange(_session.Events.Where(item => Matches(item.Category) || Matches(item.Text)));

            _eventList.RefreshItems();

            if (_follow && _events.Count > 0)
                _eventList.ScrollToItem(_events.Count - 1);
        }

        private bool Matches(string text) => string.IsNullOrEmpty(_search) || text.IndexOf(_search, StringComparison.OrdinalIgnoreCase) >= 0;

        private void ShowReports()
        {
            // The preview goes through all the redaction: not worth it for every event while nobody looks
            if (_tabs.selectedTabIndex != ReportsTab)
                return;

            _reports.Clear();

            if (_session != null)
            {
                var options = CrashReporter.Options ?? new CrashReporterOptions();
                var time = _wasLive ? DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() : _session.LastWriteAt;
                _reports.Add(ReportWriter.WriteProblem("(what the player writes)", _session, time, options.MaxDetailsLength, options.LineBreakLength));
                _reports.AddRange(CrashReporter.SentReports);
            }

            _reportList.RefreshItems();

            if (_reports.Count > 0 && (_reportList.selectedIndex < 0 || _reportList.selectedIndex >= _reports.Count))
                _reportList.selectedIndex = 0;

            ShowReport();
        }

        private void ShowReport()
        {
            var index = _reportList.selectedIndex;
            var details = index >= 0 && index < _reports.Count ? _reports[index].Details : string.Empty;

            // Setting the same text would drop the selection
            if (_reportText.value != details)
                _reportText.SetValueWithoutNotify(details);

            var options = CrashReporter.Options ?? new CrashReporterOptions();
            var length = details.Length + details.Count(character => character == '\n') * (options.LineBreakLength - 1);
            _reportLength.text = details.Length == 0 ? "No reports" : $"{length} of {options.MaxDetailsLength} characters";
        }

        private void ShowOptions()
        {
            _options.Clear();
            var options = CrashReporter.Options;

            if (options == null)
            {
                _options.Add(new HelpBox("Known once the game has called CrashReporter.Start.", HelpBoxMessageType.Info));
                return;
            }

            _options.Add(new HelpBox("Set in code, where the game calls CrashReporter.Start.", HelpBoxMessageType.Info));
            AddOption("Sink", options.Sink == null ? "none: nothing is sent" : options.Sink.GetType().Name);
            AddOption("Max Details Length", ToText(options.MaxDetailsLength));
            AddOption("Line Break Length", ToText(options.LineBreakLength));
            AddOption("Max Errors Per Launch", ToText(options.MaxErrorsPerLaunch));
            AddOption("Max Logged Errors Per Launch", options.MaxLoggedErrorsPerLaunch == 0 ? "0: exceptions only" : ToText(options.MaxLoggedErrorsPerLaunch));
            AddOption("Should Report Error", options.ShouldReportError == null ? "no filter" : "filtered by the game");
            AddOption("Ignored Frame Prefixes", string.Join("  ", options.IgnoredFramePrefixes));
            AddOption("Detect Unexpected Close", options.DetectUnexpectedClose ? "on" : "off");
            AddOption("Directory", GetFolder());
        }

        private void AddOption(string title, string value)
        {
            var field = new TextField(title) { value = value, isReadOnly = true };
            field.labelElement.style.minWidth = 200;
            _options.Add(field);
        }

        private static string GetFolder() => Path.GetFullPath(CrashReporter.Options?.Directory ?? CrashReporter.DefaultDirectory);

        private static void OpenFolder()
        {
            var folder = GetFolder();

            if (Directory.Exists(folder))
                EditorUtility.OpenWithDefaultApp(folder);
            else
                Debug.LogWarning($"[CrashReporter] {folder} doesn't exist yet: it is made when the reporter first starts.");
        }

        private static string ToClock(long time) => DateTimeOffset.FromUnixTimeMilliseconds(time).ToLocalTime().ToString("HH:mm:ss.f", CultureInfo.InvariantCulture);

        private static string ToText(int value) => value.ToString(CultureInfo.InvariantCulture);
    }
}
