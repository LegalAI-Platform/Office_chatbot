using Office.Application.Texts;
using Office.Application.Urf;

namespace Office.UnitTests;

/// <summary>
/// DECISIONS v1.119 (TASK 22 Part C; the owner: «لو هي مطلقة أو أرملة… لازم يكون في وثيقة… لا بلاش تقول لها تبعت… تجيبها
/// المكتب… في كده تنبيه»): the divorce paper or the death certificate is said early (urf_bring_paper) and brought to the office,
/// never asked for as a picture after the receipt.
/// </summary>
public sealed partial class BookingFlowTests
{
    private void PaperTextsOn()
    {
        _texts[TextKeys.UrfBringPaper] = new ApprovedText(TextKeys.UrfBringPaper, 1, "هاتوا {{paper}}", 300, true);
        _texts[TextKeys.UrfPaperAtOffice] = new ApprovedText(TextKeys.UrfPaperAtOffice, 1, "مش هنا: {{paper}}", 300, true);
    }

    [Theory]
    [InlineData("divorced", "مستند الطلاق أو حكم الخلع")]
    [InlineData("khul", "مستند الطلاق أو حكم الخلع")]
    [InlineData("widow", "شهادة وفاة الزوج السابق")]
    public async Task Her_past_says_at_once_which_paper_to_bring_then_the_next_question(string past, string paper)
    {
        await ToTheWifePast();
        PaperTextsOn();
        var reply = await Answer(UrfStep.WifePast, past);
        Assert.Equal([TextKeys.UrfBringPaper, TextKeys.UrfAskWitnesses], Keys(reply));
        Assert.Equal($"هاتوا {paper}", reply.Actions[0].Text);

        // said once: the next answer goes on without it, and the offer names the paper as brought
        var times = await Answer(UrfStep.Witnesses, "office");
        Assert.DoesNotContain(TextKeys.UrfBringPaper, Keys(times));
        Assert.Contains($"{paper} (تتجاب المكتب)", times.Actions.Single().Text);
    }

    [Fact]
    public async Task A_first_marriage_has_no_paper_to_bring()
    {
        await ToTheWifePast();
        PaperTextsOn();
        Assert.Equal([TextKeys.UrfAskGuardian], Keys(await Answer(UrfStep.WifePast, "first")));
    }

    [Fact]
    public async Task After_the_receipt_the_paper_is_not_asked_for_as_a_picture()
    {
        await ToTheWifePast();
        PaperTextsOn();
        await Answer(UrfStep.WifePast, "divorced");
        var times = await Answer(UrfStep.Witnesses, "office");
        await Press(times.Actions.Single().Interactive!.Choices[0].Id);

        var paid = await Receipt();
        Assert.Equal([TextKeys.BookingPaid, TextKeys.UrfSendDocuments, TextKeys.UrfPaperAtOffice], Keys(paid));
        Assert.Equal("ابعت بطاقة الزوج، وبطاقة الزوجة", paid.Actions[1].Text);
        Assert.Equal("مش هنا: مستند الطلاق أو حكم الخلع", paid.Actions[2].Text);
    }
}

public sealed class UrfPaperTests
{
    private static UrfCase Marriage(string? past, string? witnesses = null, string? guardian = null) =>
        UrfCase.Start(Guid.NewGuid(), UrfCase.Marriage) with { HusbandAge = 30, WifeAge = 25, WifePast = past, Witnesses = witnesses, Guardian = guardian };

    [Theory]
    [InlineData("first", null)]
    [InlineData("divorced", "مستند الطلاق أو حكم الخلع")]
    [InlineData("khul", "مستند الطلاق أو حكم الخلع")]
    [InlineData("widow", "شهادة وفاة الزوج السابق")]
    [InlineData(null, null)]
    public void The_paper_of_each_past(string? past, string? paper) => Assert.Equal(paper, UrfCase.Paper(past));

    [Fact]
    public void A_divorced_wife_sends_the_ids_and_brings_the_paper()
    {
        var c = Marriage("divorced", witnesses: "own");
        Assert.Equal("بطاقة الزوج، وبطاقة الزوجة، وبطاقتين الشاهدين", c.ToSend());
        Assert.Equal("بطاقة الزوج، وبطاقة الزوجة، ومستند الطلاق أو حكم الخلع (تتجاب المكتب)، وبطاقتين الشاهدين", c.Documents());
    }

    [Fact]
    public void A_widow_brings_the_death_certificate()
    {
        var c = Marriage("widow", witnesses: "office");
        Assert.Equal("بطاقة الزوج، وبطاقة الزوجة", c.ToSend());
        Assert.Contains("شهادة وفاة الزوج السابق (تتجاب المكتب)", c.Documents());
    }

    [Fact]
    public void A_first_marriage_sends_everything_as_before()
    {
        var c = Marriage("first", witnesses: "own", guardian: "father");
        Assert.Equal(c.ToSend(), c.Documents());
        Assert.Equal("بطاقة الزوج، وبطاقة الزوجة، وبطاقة الولي (الأب)، وبطاقتين الشاهدين", c.ToSend());
    }
}
