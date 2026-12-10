using System;
using System.Numerics;
using Echokraut.DataClasses;
using Echokraut.Helper.Functional;
using Echokraut.Localization;
using KamiToolKit.UI.Nodes;
using KamiToolKit.UI.Nodes.Layout;

using static Echokraut.Windows.Native.NativeNodeFactory;
namespace Echokraut.Windows.Native;

public sealed unsafe partial class NativeConfigWindow
{
    // ── Phonetics fields ─────────────────────────────────────────────────────

    // Persistent header area (headers, filters, add row) — never cleared
    private HorizontalListNode? _phonFilterRow;   // Column headers
    private HorizontalListNode? _phonAddRow;      // Filter inputs
    private HorizontalLineNode? _phonHeaderSep1;  // Separator
    private HorizontalListNode? _phonHeaderSep2;  // Add new row

    private ListNode<PhoneticCorrection, PhoneticsRowNode>? _phonList;
    private RecycledListScrollView<PhoneticCorrection, PhoneticsRowNode>? _phonListView;

    private string _phonFilterOrigText = "";
    private string _phonFilterCorrText = "";
    private string _phonBuiltFilterOrig = "";
    private string _phonBuiltFilterCorr = "";
    private string _phonNewOrigText = "";
    private string _phonNewCorrText = "";

    private bool _phonNeedRebuild;
    private bool _phonBuilt;

    // Column widths (computed at setup)
    private float _phonColField;
    private float _phonColBtn;
    private float _phonColBtnPadL;

    private void SetupPhonetics()
    {
        var w = _contentWidth;
        var y = _topContentPos.Y;
        var x = _topContentPos.X;

        // 40% each field, button auto-sized and centered in remaining space
        _phonColField = (w - 2 * 4) * 0.42f; // 42% of width minus gaps
        var addBtn = Button(Loc.S("Add"), 60, () =>
        {
            if (string.IsNullOrWhiteSpace(_phonNewOrigText)) return;
            _npcData.UpsertPhoneticCorrection(_phonNewOrigText.Trim(), _phonNewCorrText.Trim());
            _phonNeedRebuild = true;
        });
        _phonColBtn = addBtn.Size.X;
        var remaining = w - _phonColField * 2 - _phonColBtn - 3 * 4;
        _phonColBtnPadL = remaining / 2;

        // Row 1: Column headers
        _phonFilterRow = new HorizontalListNode
        {
            Size = new Vector2(w, 20),
            ItemSpacing = 4,
            Position = new Vector2(x, y),
        };
        _phonFilterRow.AddNode(Label(Loc.S("Original"), _phonColField));
        _phonFilterRow.AddNode(Label(Loc.S("Corrected"), _phonColField));
        _phonFilterRow.AddNode(Label("", _phonColBtn + remaining));

        // Row 2: Filter inputs below headers
        _phonAddRow = new HorizontalListNode
        {
            Size = new Vector2(w, 28),
            ItemSpacing = 4,
            Position = new Vector2(x, y + 20),
        };
        _phonAddRow.AddNode(Input(Loc.S("Filter"), _phonColField, 40, "",
            v => { _phonFilterOrigText = v; _phonNeedRebuild = true; }));
        _phonAddRow.AddNode(Input(Loc.S("Filter"), _phonColField, 40, "",
            v => { _phonFilterCorrText = v; _phonNeedRebuild = true; }));
        _phonAddRow.AddNode(Spacer(_phonColBtn + remaining, 28));

        _phonHeaderSep1 = new HorizontalLineNode
        {
            Size = new Vector2(w, 4),
            Position = new Vector2(x, y + 50),
        };

        // Row 3: Add new correction inputs (button centered in remaining space)
        _phonHeaderSep2 = new HorizontalListNode
        {
            Size = new Vector2(w, 28),
            ItemSpacing = 4,
            Position = new Vector2(x, y + 56),
        };
        _phonHeaderSep2.AddNode(Input(Loc.S("New original"), _phonColField, 40, "",
            v => { _phonNewOrigText = v; }));
        _phonHeaderSep2.AddNode(Input(Loc.S("New corrected"), _phonColField, 40, "",
            v => { _phonNewCorrText = v; }));
        _phonHeaderSep2.AddNode(Spacer(_phonColBtnPadL, 28));
        _phonHeaderSep2.AddNode(addBtn);

        PhoneticsRowNode.FieldWidth = _phonColField;
        PhoneticsRowNode.ButtonPadLeft = _phonColBtnPadL;

        var dataY = y + 88;
        var dataH = _topContentPos.Y + _topContentSize.Y - dataY;
        // Everything before Size: setting Size creates the rows, which take EnableSelection and
        // NodeReferenceData at creation.
        _phonList = new ListNode<PhoneticCorrection, PhoneticsRowNode>
        {
            EnableSelection = false,
            AutoResetScroll = false,
            ItemSpacing = 0,
            NodeReferenceData = new PhoneticsRowContext(DeletePhoneticCorrection),
            PlaceholderStringTextId = 0,
            PlaceholderString = Loc.S("No phonetic corrections found."),
            Size = new Vector2(w, dataH),
            Position = new Vector2(x, dataY),
        };
        _phonListView ??= new RecycledListScrollView<PhoneticCorrection, PhoneticsRowNode>(() => _phonList);
    }

    private void DeletePhoneticCorrection(PhoneticCorrection correction)
    {
        _npcData.DeletePhoneticCorrection(correction.OriginalText);
        _phonNeedRebuild = true;
    }

    private void AddPhoneticsNodes()
    {
        AddNode(_phonFilterRow!);
        AddNode(_phonHeaderSep1!);
        AddNode(_phonAddRow!);
        AddNode(_phonHeaderSep2!);
        AddNode(_phonList!);
    }

    // OnSetup recreates the filter and add inputs empty.
    partial void ResetPhoneticsListState()
    {
        _phonBuilt = false;
        _phonFilterOrigText = "";
        _phonFilterCorrText = "";
        _phonBuiltFilterOrig = "";
        _phonBuiltFilterCorr = "";
        _phonNewOrigText = "";
        _phonNewCorrText = "";
    }

    partial void AddPhoneticsSweep(E2eUi.E2eSweepSteps steps) => steps.List("phonetics", _phonListView);

    private void ShowPhoneticsSection(bool visible)
    {
        SetVisible(_phonFilterRow, visible);
        SetVisible(_phonHeaderSep1, visible);
        SetVisible(_phonAddRow, visible);
        SetVisible(_phonHeaderSep2, visible);
        SetRecycledListVisible(_phonList, visible);

        if (visible && !_phonBuilt)
            _phonNeedRebuild = true;
    }

    private void UpdatePhonetics()
    {
        if (_activeTopTab != 2) return;

        if (_phonNeedRebuild)
        {
            _phonNeedRebuild = false;
            _phonBuilt = true;
            RebuildPhoneticsList();
        }

        RecycledListHover.Update(_phonList);
    }

    private void RebuildPhoneticsList()
    {
        var list = _phonList;
        var view = _phonListView;
        if (list == null || view == null) return;

        var filterChanged =
            !string.Equals(_phonFilterOrigText, _phonBuiltFilterOrig, StringComparison.Ordinal) ||
            !string.Equals(_phonFilterCorrText, _phonBuiltFilterCorr, StringComparison.Ordinal);
        _phonBuiltFilterOrig = _phonFilterOrigText;
        _phonBuiltFilterCorr = _phonFilterCorrText;

        list.PlaceholderString = Loc.S("No phonetic corrections found.");
        // Read before Options: after a shrink no row is visible any more and this would be -1.
        var first = view.FirstVisible;
        list.Options = PhoneticsListView.Filter(_npcData.GetPhoneticCorrections(), _phonFilterOrigText, _phonFilterCorrText);
        // The Options setter does not refresh collision; ScrollTo runs the list's own scroll handler, which does.
        view.ScrollTo(filterChanged || first < 0 ? 0 : first);
    }
}
