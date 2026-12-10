using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using System.Threading.Tasks;
using Echokraut.DataClasses;
using Echotools.Logging.DataClasses;
using Echokraut.Enums;
using Echokraut.Helper.Functional;
using Echotools.Logging.Enums;
using Echokraut.Localization;
using Echokraut.Services;
using FFXIVClientStructs.FFXIV.Component.GUI;
using KamiToolKit;
using KamiToolKit.UI.Nodes;
using KamiToolKit.UI.Nodes.ComponentNode;
using KamiToolKit.UI.Nodes.Layout;

using static Echokraut.Windows.Native.NativeNodeFactory;
namespace Echokraut.Windows.Native;

/// <summary>
/// Shared builder for Alltalk instance UI sections used by both NativeConfigWindow and NativeFirstTimeWindow.
/// Ensures the local instance controls (path, start/stop of an existing install) and remote instance controls are always identical.
/// </summary>
public static class NativeAlltalkBuilder
{
    /// <summary>All nodes created for a local instance section. Rows come from <see cref="AlltalkLocalRows"/>:
    /// no install rows (new AllTalk installs are no longer offered), start/stop only for an existing install.</summary>
    public class LocalInstanceNodes
    {
        public TextInputNode InstallPathInput = null!;
        public TextNode ValidationLabel = null!;
        public TextNode NoInstallHintLabel = null!;
        public CheckboxNode AutoStartCheck = null!;
        public TextButtonNode StartButton = null!;
        public TextButtonNode StopButton = null!;
        public HorizontalListNode StartStopRow = null!;

        private string? _detectedRoot;
        private long _detectedAt;
        private bool _detected;

        /// <summary>All nodes in display order, for adding to a list or collapsible section.</summary>
        public NodeBase[] AllNodes => [InstallPathInput, ValidationLabel, NoInstallHintLabel, AutoStartCheck, StartStopRow];

        /// <summary>The rows to show now; the install folder is looked up at most once a second.</summary>
        public IReadOnlyList<AlltalkLocalRow> Rows(Configuration config)
        {
            var now = Environment.TickCount64;
            if (_detectedRoot != config.TtsInstallRoot || now - _detectedAt >= 1000)
            {
                _detectedRoot = config.TtsInstallRoot;
                _detectedAt = now;
                _detected = TtsInstallDetection.IsAllTalkInstalled(config.TtsInstallRoot);
            }
            return AlltalkLocalRows.For(config, _detected);
        }

        /// <summary>Whether <paramref name="node"/> belongs to one of <paramref name="rows"/>. The validation
        /// label rides with the path row and shows only while the path is invalid.</summary>
        public bool IsShownFor(NodeBase node, IReadOnlyList<AlltalkLocalRow> rows, Configuration config)
        {
            if (node == InstallPathInput) return rows.Contains(AlltalkLocalRow.InstallPath);
            if (node == ValidationLabel)
                return rows.Contains(AlltalkLocalRow.InstallPath) && !ValidateInstallPath(config.TtsInstallRoot).isValid;
            if (node == NoInstallHintLabel) return rows.Contains(AlltalkLocalRow.NoInstallHint);
            if (node == AutoStartCheck) return rows.Contains(AlltalkLocalRow.AutoStart);
            if (node == StartStopRow) return rows.Contains(AlltalkLocalRow.StartStop);
            return false;
        }

        /// <summary>Updates button labels, dimming, and validation each frame.
        /// <paramref name="batchActive"/> locks Start while a long-running operation (harvest /
        /// voice pack download / import-export) is in flight.</summary>
        public void Update(Configuration config, IAlltalkInstanceService alltalkInstance, bool batchActive = false)
        {
            var (pathValid, validationMsg) = ValidateInstallPath(config.TtsInstallRoot);

            if (!pathValid && ValidationLabel.String != validationMsg)
                ValidationLabel.String = validationMsg;

            StartButton.String = alltalkInstance.InstanceStarting ? Loc.S("Starting...")
                : alltalkInstance.InstanceRunning ? Loc.S("Running") : Loc.S("Start");
            Dim(StartButton, pathValid
                && !alltalkInstance.InstanceRunning
                && !alltalkInstance.InstanceStarting
                && !batchActive);
            // Stop button stays available during a batch — that's the canonical "stop the
            // running op" affordance. (The stop button on this row stops the AllTalk
            // instance, not the batch op, but it's still operationally fine to allow:
            // batches don't depend on AllTalk being up — harvest works on game data only,
            // the voice pack download writes into the same voice folder.)
            Dim(StopButton, (alltalkInstance.InstanceRunning || alltalkInstance.InstanceStarting) && !alltalkInstance.InstanceStopping);
        }
    }

    /// <summary>All nodes created for a remote instance section.</summary>
    public class RemoteInstanceNodes
    {
        public TextInputNode BaseUrlInput = null!;
        public TextButtonNode TestConnectionButton = null!;
        public TextNode ConnectionResultLabel = null!;

        public NodeBase[] AllNodes => [BaseUrlInput, TestConnectionButton, ConnectionResultLabel];
    }

    /// <summary>Creates the local instance UI nodes. Order matches the ImGui version.</summary>
    /// <param name="setInstallRoot">The wizard passes its controller's action; null = write the config directly (Backend tab).</param>
    public static LocalInstanceNodes BuildLocalInstance(float width, Configuration config, IAlltalkInstanceService alltalkInstance,
        Action<string>? setInstallRoot = null)
    {
        var nodes = new LocalInstanceNodes();

        // Backfill the canonical default into existing configs that have an empty install
        // root. The property's C#-side default only applies on fresh deserialize — old configs
        // with an empty value keep the empty string, which renders an empty input field and
        // looks broken. Persist the default once so the UI shows a sensible starting value.
        if (string.IsNullOrWhiteSpace(config.TtsInstallRoot))
        {
            config.TtsInstallRoot = Configuration.DefaultTtsInstallRoot;
            config.Save();
        }

        // Install path (shared TTS install root)
        nodes.InstallPathInput = Input(Loc.S("Local install path (no spaces or dashes)"), width, 128,
            config.TtsInstallRoot,
            setInstallRoot ?? (v => { config.TtsInstallRoot = v; config.Save(); }));

        // Validation label - shown while the path is invalid (IsShownFor)
        nodes.ValidationLabel = new TextNode
        {
            Size = new Vector2(width, 18),
            String = Loc.S("The Alltalk path must not be empty.\r\nPlease enter a valid path."),
            FontType = FontType.Axis,
            FontSize = 12,
            TextColor = new Vector4(1f, 0.3f, 0.3f, 1f),
        };

        nodes.NoInstallHintLabel = new TextNode
        {
            Size = new Vector2(width, 36),
            String = Loc.S(AlltalkLocalRows.NoInstallHint),
            FontType = FontType.Axis,
            FontSize = 12,
            TextColor = new Vector4(1f, 0.75f, 0.3f, 1f),
        };
        nodes.NoInstallHintLabel.AddTextFlags(TextFlags.WordWrap | TextFlags.MultiLine);

        // Auto-start
        nodes.AutoStartCheck = Check(Loc.S("Auto-start local instance on plugin load"), width,
            config.Alltalk.AutoStartLocalInstance,
            v =>
            {
                config.Alltalk.AutoStartLocalInstance = v;
                config.Save();
                if (v && config.Alltalk.LocalInstall && !alltalkInstance.InstanceRunning && !alltalkInstance.InstanceStarting)
                    alltalkInstance.StartInstance();
            });

        // Start/Stop row — size Start to fit longest dynamic label
        nodes.StartButton = Button(Loc.S("Start"), 80, () => Task.Run(() => alltalkInstance.StartInstance()));
        var startMaxW = new[] { Loc.S("Start"), Loc.S("Starting..."), Loc.S("Running") }
            .Max(s => nodes.StartButton.LabelNode.GetTextDrawSize(s).X) + 36;
        if (startMaxW > nodes.StartButton.Width)
            nodes.StartButton.Size = new Vector2(startMaxW, 24);
        nodes.StopButton = Button(Loc.S("Stop"), 80, () => Task.Run(() => alltalkInstance.StopInstance(new EKEventId(0, TextSource.Backend))));
        nodes.StartStopRow = new HorizontalListNode { Size = new Vector2(width, 26), ItemSpacing = 4 };
        nodes.StartStopRow.AddNode(nodes.StartButton);
        nodes.StartStopRow.AddNode(nodes.StopButton);

        return nodes;
    }

    /// <summary>Creates the remote instance UI nodes.</summary>
    public static RemoteInstanceNodes BuildRemoteInstance(float width, Configuration config, IBackendService backend)
    {
        var nodes = new RemoteInstanceNodes();

        nodes.BaseUrlInput = Input(Loc.S("Alltalk base URL"), width, 80, config.Alltalk.BaseUrl,
            v => { config.Alltalk.BaseUrl = v; config.Save(); });

        nodes.TestConnectionButton = Button(Loc.S("Test"), 60, () => { });
        nodes.ConnectionResultLabel = new TextNode
        {
            Size = new Vector2(width, 20),
            String = " ",
            FontType = FontType.Axis,
            FontSize = 12,
            TextColor = LabelColor,
        };

        return nodes;
    }

    /// <summary>
    /// Validates the AllTalk install path. Returns (isValid, errorMessage).
    /// Checks: not empty, rooted (absolute), no invalid path characters, no spaces or dashes in path.
    /// </summary>
    public static (bool isValid, string message) ValidateInstallPath(string? path)
    {
        if (string.IsNullOrWhiteSpace(path))
            return (false, Loc.S("The Alltalk path must not be empty.\r\nPlease enter a valid path."));

        // Must be an absolute/rooted path (e.g. C:\... or /home/...)
        if (!System.IO.Path.IsPathRooted(path))
            return (false, Loc.S("Please enter an absolute path (e.g. C:\\LocalTTS)."));

        // Check for invalid path characters
        var invalidChars = System.IO.Path.GetInvalidPathChars();
        if (path.IndexOfAny(invalidChars) >= 0)
            return (false, Loc.S("The path contains invalid characters."));

        // No spaces or dashes (AllTalk / conda don't handle them well)
        if (path.Contains(' ') || path.Contains('-'))
            return (false, Loc.S("The path must not contain spaces or dashes."));

        // Reject drive-root-only paths like "C:\" or "C:". The installer drops a ZIP
        // alongside other content directly into the install path, then extracts a
        // sub-folder, then runs a sub-process whose working dir is that folder. Writing
        // to a drive root requires admin on Windows; without it File.WriteAllBytes throws
        // UnauthorizedAccessException, which on the Task-Run thread isn't observed by the
        // outer catch and the UI sticks at its first install status forever. Force a
        // subfolder so we get fail-fast validation here instead of a silent hang.
        var trimmed = path.TrimEnd('\\', '/').Trim();
        var parent = System.IO.Path.GetDirectoryName(trimmed);
        if (string.IsNullOrEmpty(parent))
            return (false, Loc.S("The path must point to a subfolder, not the root of a drive (e.g. C:\\LocalTTS)."));

        return (true, string.Empty);
    }

}
