using System.Runtime.InteropServices;
using System.Text;
using CrispySearchbar.Core.Emoji;
using CrispySearchbar.Platform;
using Xunit;

namespace CrispySearchbar.Ui.Tests;

/// <summary>Native controls are never shown, focused or sent global input.</summary>
public sealed class WindowsEmojiTextSenderTests
{
    private const string Sequence = "👩🏽‍💻❤️🇨🇳";

    [Theory]
    [InlineData("Edit", true, true)]
    [InlineData("RichEdit20W", true, false)]
    [InlineData("RICHEDIT50W", true, false)]
    [InlineData("WindowsForms10.Edit.app.0.390be75_r3_ad1", true, true)]
    [InlineData("WindowsForms10.RICHEDIT50W.app.0.390be75_r3_ad1", true, false)]
    [InlineData("WindowsForms10.CustomEdit.app.0.390be75_r3_ad1", false, false)]
    [InlineData("EditWrapper", false, false)]
    public void OnlyKnownEditorClassesUseSelectionReplacement(string name, bool expected, bool plain)
    {
        Assert.Equal(expected, WindowsEmojiTextSender.IsEdit(name, out var plainEdit));
        Assert.Equal(plain, plainEdit);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void EveryBundledSequenceReachesAUnicodeEditIntact(bool rich)
    {
        if (!OperatingSystem.IsWindows())
            return;
        using var editor = new Editor(rich: rich);
        foreach (var entry in EmojiResources.LoadIndex().Entries)
        {
            editor.Select(0, -1);
            Assert.True(editor.Insert(entry.Sequence), Convert.ToHexString(Encoding.Unicode.GetBytes(entry.Sequence)));
            Assert.Equal(entry.Sequence, editor.Text);
            var inputs = EmojiTextInputService.CreateUnicodeInputs(entry.Sequence);
            Assert.Equal(entry.Sequence.Length * 2, inputs.Length);
            for (var i = 0; i < entry.Sequence.Length; i++)
            {
                Assert.Equal(entry.Sequence[i], (char)inputs[2 * i].Keyboard.Scan);
                Assert.Equal(entry.Sequence[i], (char)inputs[2 * i + 1].Keyboard.Scan);
            }
        }
    }

    [Theory]
    [InlineData(false, Sequence)]
    [InlineData(true, "👩🏽‍💻")]
    [InlineData(true, "🇨🇳")]
    public void SelectionIsReplacedOnceAndCanBeUndone(bool rich, string text)
    {
        if (!OperatingSystem.IsWindows())
            return;
        using var editor = new Editor("[old]", style: 0x44, rich: rich);
        editor.Select(1, 4);
        Assert.True(editor.Insert(text));
        Assert.Equal($"[{text}]", editor.Text);
        editor.Message(0x00C7); // EM_UNDO
        Assert.Equal("[old]", editor.Text);
    }

    [Fact]
    public void LongDocumentUsesFullWidthCaretPositions()
    {
        if (!OperatingSystem.IsWindows())
            return;
        var prefix = string.Concat(Enumerable.Repeat("aaaaaaaa\r\n", 7000));
        using var editor = new Editor(prefix + "[]", style: 0x44);
        editor.Message(0x00C5, 100000); // EM_SETLIMITTEXT
        editor.Select(prefix.Length + 1, prefix.Length + 1);
        Assert.True(editor.Insert(Sequence));
        Assert.Equal(prefix + $"[{Sequence}]", editor.Text);
    }

    [Theory]
    [InlineData(0x0800)] // read-only
    [InlineData(0x0020)] // password
    [InlineData(0x2000)] // numeric
    public void NeverOverridesEditRestrictions(uint style)
    {
        if (!OperatingSystem.IsWindows())
            return;
        using var editor = new Editor("123", style);
        editor.Select(0, -1);
        Assert.False(editor.Insert(Sequence));
        Assert.Equal("123", editor.Text);
    }

    [Fact]
    public void RefusesToTruncateAnEmojiAtTheTextLimit()
    {
        if (!OperatingSystem.IsWindows())
            return;
        using var editor = new Editor("[]");
        editor.Select(1, 1);
        editor.Message(0x00C5, Sequence.Length + 1);
        Assert.False(editor.Insert(Sequence));
        Assert.Equal("[]", editor.Text);
        editor.Message(0x00C5, Sequence.Length + 2);
        Assert.True(editor.Insert(Sequence));
        Assert.Equal($"[{Sequence}]", editor.Text);
    }

    [Fact]
    public void TargetCheckGuardsBothMessagePaths()
    {
        if (!OperatingSystem.IsWindows())
            return;
        using var editor = new Editor("[]");
        editor.Select(1, 1);
        Assert.False(WindowsEmojiTextSender.ReplaceSelection(editor.Window, Sequence, () => false));
        Assert.False(WindowsEmojiTextSender.SendCharacters(editor.Window, Sequence, () => false));
        Assert.Equal("[]", editor.Text);
        Assert.True(WindowsEmojiTextSender.SendCharacters(editor.Window, Sequence, () => true));
        Assert.Equal($"[{Sequence}]", editor.Text);
    }

    private sealed class Editor : IDisposable
    {
        private readonly IntPtr _library;
        private readonly IntPtr _parent;
        public IntPtr Window { get; }

        public Editor(string text = "", uint style = 0, bool rich = false)
        {
            if (rich)
                _library = NativeLibrary.Load("msftedit.dll", typeof(Editor).Assembly, DllImportSearchPath.System32);
            _parent = CreateWindowEx(0, "Static", "", 0x80000000, 0, 0, 600, 100, 0, 0, 0, 0);
            Assert.NotEqual(IntPtr.Zero, _parent);
            Window = CreateWindowEx(0, rich ? "RichEdit50W" : "Edit", "",
                0x50800080 | style, 0, 0, 600, 100, _parent, 0, 0, 0); // WS_CHILD | WS_VISIBLE | WS_BORDER | ES_AUTOHSCROLL
            Assert.NotEqual(IntPtr.Zero, Window);
            Assert.True(SetWindowText(Window, text));
        }

        public string Text
        {
            get
            {
                var text = new StringBuilder((int)Message(0x000E) + 1);
                ReadText(Window, 0x000D, text.Capacity, text);
                return text.ToString();
            }
        }

        public void Select(int start, int end) => Message(0x00B1, start, end);
        public nint Message(uint message, nint wParam = 0, nint lParam = 0)
            => SendMessage(Window, message, wParam, lParam);

        public bool Insert(string text) => WindowsEmojiTextSender.ReplaceSelection(
            Window, text, () => true, plainEdit: _library == 0);

        public void Dispose()
        {
            DestroyWindow(_parent);
            if (_library != IntPtr.Zero)
                NativeLibrary.Free(_library);
        }

        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        private static extern nint CreateWindowEx(uint exStyle, string name, string text, uint style,
            int x, int y, int width, int height, nint parent, nint menu, nint instance, nint param);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        private static extern nint SendMessage(nint window, uint message, nint wParam, nint lParam);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        private static extern bool SetWindowText(nint window, string text);
        [DllImport("user32.dll", CharSet = CharSet.Unicode, EntryPoint = "SendMessageW")]
        private static extern nint ReadText(nint window, uint message, nint count, StringBuilder text);
        [DllImport("user32.dll")] private static extern bool DestroyWindow(nint window);
    }
}
