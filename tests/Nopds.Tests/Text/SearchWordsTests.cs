using Nopds.Domain.Text;

namespace Nopds.Tests.Text;

public class SearchWordsTests
{
    [Theory]
    [InlineData("COOK, COMA", "COOK|COMA")]
    [InlineData("ТОЛСТОЙ Л.Н.", "ТОЛСТОЙ|Л|Н")]
    [InlineData("SCI-FI  «WAR» WAR", "SCI|FI|WAR")]
    [InlineData("1984", "1984")]
    [InlineData("???", "")]
    [InlineData("", "")]
    public void Splits_at_spaces_and_punctuation(string key, string words) => Assert.Equal(words, string.Join('|', SearchWords.Split(key)));

    [Fact]
    public void Keeps_the_longest_words_of_a_long_query_in_order() =>
        Assert.Equal(["ONE", "THREE", "FOUR", "FIVE", "SEVEN", "EIGHT", "NINE", "ELEVEN"],
            SearchWords.Split("ONE A THREE FOUR FIVE BE SEVEN EIGHT NINE ELEVEN"));

    [Theory]
    [InlineData("И", true)]
    [InlineData("AN", true)]
    [InlineData("THE", false)]
    [InlineData("三体", false)] // written without spaces: a word can start anywhere
    public void Short_words(string word, bool isShort) => Assert.Equal(isShort, SearchWords.IsShort(word));

    [Fact]
    public void Text_has_one_space_before_every_word() =>
        Assert.Equal(" WAR AND PEACE VOL 1 TOLSTOY LEO", SearchWords.TextOf(["WAR AND PEACE (VOL. 1)", "TOLSTOY LEO", ""]));
}
