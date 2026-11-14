using Office.Application.Writing;

namespace Office.UnitTests;

/// <summary>
/// Branch nehad (security scan, T-07): the AI's «meanings» go into the approved «حضرتك قصدك …؟» as they are, so only a plain
/// short Arabic paraphrase passes: never a link or a domain, a number, a foreign script or a long text.
/// </summary>
public sealed class MeaningGuardTests
{
    [Theory]
    [InlineData("إن العقد العرفي يتسجل")]
    [InlineData("إن العقد يبقى قانوني ومضمون")] // the owner's own example (v1.76): asked back as a question
    [InlineData("تعرف تفاصيل الخدمة")]
    public void A_plain_short_paraphrase_passes(string meaning) => Assert.True(ReplyGuard.SafeMeaning(meaning));

    [Theory]
    [InlineData("تدخل على t.me/scam")]          // a link without http
    [InlineData("visit bit.ly/x")]              // Latin
    [InlineData("كلّم رقم ٠١٠١٢٣٤٥٦٧٨")]          // a number (Arabic-Indic digits)
    [InlineData("كلمة كلمة كلمة كلمة كلمة كلمة كلمة كلمة كلمة كلمة كلمة")] // eleven words
    [InlineData("")]
    public void Anything_else_is_refused(string meaning) => Assert.False(ReplyGuard.SafeMeaning(meaning));
}
