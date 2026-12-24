#if !WINDOWS
using Zangetsu.Hands;

namespace Zangetsu.Tests;

public sealed class LinuxDesktopTests
{
    [Fact]
    public void Tesseract_tsv_is_parsed_into_offset_words_and_grouped_lines()
    {
        const string tsv = """
            level	page_num	block_num	par_num	line_num	word_num	left	top	width	height	conf	text
            4	1	1	1	1	0	10	20	200	30	-1	
            5	1	1	1	1	1	10	20	60	24	95.2	Sign
            5	1	1	1	1	2	78	20	35	24	92.0	In
            5	1	1	1	1	3	120	20	40	24	12.0	junk
            5	1	1	1	2	1	10	70	90	26	88.5	Settings
            """;

        var words = Ocr.ParseTsv(tsv, offsetX: 100, offsetY: 50);
        Assert.Equal(3, words.Count);
        Assert.Equal("Sign", words[0].Text);
        Assert.Equal(110, words[0].X);
        Assert.Equal(70, words[0].Y);

        var targets = Ocr.ToTargets(words, (nint)42);
        var line = Assert.Single(targets, t => t.Name == "Sign In");
        Assert.Equal(110, line.X);
        Assert.Equal(70, line.Y);
        Assert.Equal(103, line.W);
        Assert.Contains(targets, t => t.Name == "Settings" && t.Kind == "text");
    }

    [Fact]
    public async Task Disarmed_hands_refuse_pointer_and_click_actions()
    {
        var prev = HandsService.InputArmed;
        HandsService.InputArmed = false;
        try
        {
            var hands = new HandsService();
            var m = HandsService.MoveTo(100, 100);
            var c = HandsService.ClickAt(100, 100);
            var p = await hands.Press("Save");
            Assert.False(m.Ok);
            Assert.False(c.Ok);
            Assert.False(p.Ok);
        }
        finally
        {
            HandsService.InputArmed = prev;
        }
    }
}
#endif
