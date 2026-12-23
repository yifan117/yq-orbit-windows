using Orbit.Core.Screen;

namespace Orbit.Core.Tests;

public class ScreenPickTests
{
    // The main display, one to its left that sits higher, and a taller one to its right.
    private static readonly ScreenArea Main = new(0, 0, 1920, 1080), Left = new(-2560, -400, 0, 1040), Right = new(1920, 0, 3000, 1920);
    private static readonly ScreenArea[] Displays = [Main, Left, Right];

    private static ScreenPick Pick(PickKind kind, int x = 100, int y = 100, bool canSwitch = false, params ScreenWindow[] windows) =>
        new(kind, Displays, windows, (x, y), canSwitch);

    [Fact]
    public void ADragInAnyDirectionIncludesBothEnds()
    {
        var pick = Pick(PickKind.Area, 300, 200);
        Assert.Null(pick.Selection);
        pick.Press();
        pick.MoveTo(100, 50);
        Assert.Equal(new ScreenArea(100, 50, 301, 201), pick.Selection);
        Assert.True(pick.Release());
    }

    [Fact]
    public void ADragCanCrossOntoADisplayWithNegativeCoordinates()
    {
        var pick = Pick(PickKind.Area, 10, 10);
        pick.Press();
        pick.MoveTo(-100, -50);
        Assert.True(pick.Release());
        var area = pick.Selection!.Value;
        Assert.Equal(new ScreenArea(-100, -50, 11, 11), area);
        Assert.Equal([
            new(0, new(0, 0, 11, 11), 100, 50),
            new(1, new(2460, 350, 2560, 411), 0, 0),
        ], ScreenCrop.Parts(area, Displays));
    }

    [Fact]
    public void AStrayClickDoesNotFinishAnArea()
    {
        var pick = Pick(PickKind.Area);
        pick.Press();
        pick.MoveTo(102, 101);
        Assert.False(pick.Release());
        Assert.False(pick.Dragging);
        Assert.Null(pick.Selection);
        Assert.False(pick.Release()); // Letting go of a press that began somewhere else.
    }

    [Fact]
    public void EnterMarksOneCornerThenTheOther()
    {
        var pick = Pick(PickKind.Area);
        Assert.False(pick.Confirm());
        pick.MoveTo(150, 130);
        Assert.True(pick.Confirm());
        Assert.Equal(new ScreenArea(100, 100, 151, 131), pick.Selection);
    }

    [Fact]
    public void ThePointerStaysOnADisplay()
    {
        var pick = Pick(PickKind.Colour, 1919, 1079);
        pick.MoveTo(1919, 1080); // Below the main display.
        Assert.Equal((1919, 1079), pick.Pointer);
        pick.MoveTo(int.MaxValue, int.MinValue);
        Assert.Equal((2999, 0), pick.Pointer);
        pick.MoveTo(-1, 1050); // Nearer the display above than the one to the side.
        Assert.Equal((0, 1050), pick.Pointer);
        Assert.Equal(new ScreenArea(0, 1050, 1, 1051), pick.Selection);
    }

    [Fact]
    public void AWindowPickTakesTheFrontWindowAndWhatShowsOfIt()
    {
        var pick = Pick(PickKind.Window, 100, 100, false, new ScreenWindow(new(50, 50, 200, 200)), new ScreenWindow(new(1000, 900, 5000, 5000)), new ScreenWindow(new(0, 0, 1920, 1080)));
        Assert.Equal(new ScreenArea(50, 50, 200, 200), pick.Selection);
        pick.MoveTo(1500, 1000);
        Assert.Equal(new ScreenArea(1000, 900, 3000, 1920), pick.Selection);
        pick.MoveTo(-1000, 0);
        Assert.Null(pick.Selection);
        Assert.False(pick.Confirm());
        pick.MoveTo(500, 500);
        pick.Press();
        Assert.True(pick.Release());
    }

    [Fact]
    public void ADisplayPickTakesTheOneUnderThePointer()
    {
        var pick = Pick(PickKind.Display);
        Assert.Equal(Main, pick.Selection);
        pick.MoveTo(-5, -5);
        Assert.Equal(Left, pick.Selection);
    }

    [Fact]
    public void SpaceSwitchesOnlyWhereItIsOffered()
    {
        var pick = Pick(PickKind.Area, canSwitch: true);
        pick.Switch();
        Assert.Equal(PickKind.Window, pick.Kind);
        pick.Switch();
        pick.Press();
        pick.Switch();
        Assert.Equal(PickKind.Area, pick.Kind); // Not part-way through a drag.
        pick.DropDrag();
        Assert.False(pick.Dragging);

        var plain = Pick(PickKind.Area);
        plain.Switch();
        Assert.Equal(PickKind.Area, plain.Kind);
        Assert.False(Pick(PickKind.Colour, canSwitch: true).CanSwitch);
    }

    [Fact]
    public void BlockedWindowsCountOnlyWhereTheyShow()
    {
        ScreenWindow secret = new(new(100, 100, 300, 300), Blocked: true), cover = new(new(90, 90, 310, 310));
        Assert.True(Pick(PickKind.Area, windows: [secret]).IsBlocked(new(0, 0, 150, 150)));
        Assert.False(Pick(PickKind.Area, windows: [secret]).IsBlocked(new(0, 0, 100, 100)));
        Assert.False(Pick(PickKind.Area, windows: [cover, secret]).IsBlocked(Main));
        Assert.True(Pick(PickKind.Area, windows: [secret, cover]).IsBlocked(Main));
    }

    [Fact]
    public void ClippingDropsWhatIsOffEveryDisplay()
    {
        Assert.Null(ScreenCrop.Clip(new(0, 5000, 10, 5010), Displays));
        Assert.Equal(new ScreenArea(0, 0, 50, 50), ScreenCrop.Clip(new(0, -30, 50, 50), [Main]));
    }

    [Fact]
    public void ColoursAndNamesAreTheSameInEveryLanguage()
    {
        Assert.Equal("#0AFF00", new Rgb(10, 255, 0).Hex);
        var before = System.Globalization.CultureInfo.CurrentCulture;
        try
        {
            System.Globalization.CultureInfo.CurrentCulture = new("th-TH"); // Another calendar.
            Assert.Equal("Orbit 2026-01-02 at 03.04.05", CaptureName.For(new(2026, 1, 2, 3, 4, 5)));
        }
        finally { System.Globalization.CultureInfo.CurrentCulture = before; }
    }

    [Fact]
    public void WordsJoinWithSpacesExceptInChineseAndJapanese()
    {
        Assert.Equal("Hello world" + Environment.NewLine + "用 Orbit 截图。", RecognisedText.Join([["Hello", "world"], ["用", "Orbit", "截", "图", "。"]]));
        Assert.Equal("안녕 하세요", RecognisedText.Join([["안녕", "하세요"]]));
        Assert.Equal("", RecognisedText.Join([[], [""]]));
        Assert.Equal(("1 line", "2 lines"), (RecognisedText.Count("a"), RecognisedText.Count("a\r\nb")));
    }

    [Fact]
    public void AVeryLongResultIsCutBetweenCharacters()
    {
        var text = RecognisedText.Join([["a" + string.Concat(Enumerable.Repeat("😀", RecognisedText.MaxLength))]]);
        Assert.InRange(text.Length, RecognisedText.MaxLength - 1, RecognisedText.MaxLength);
        Assert.False(char.IsHighSurrogate(text[^1]));
    }
}
