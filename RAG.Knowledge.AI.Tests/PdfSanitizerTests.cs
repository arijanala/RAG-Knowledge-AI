using RAG.Knowledge.AI.Infrastructure.Text;
using Xunit;

namespace RAG.Knowledge.AI.Tests;

public class PdfSanitizerTests
{
    [Fact] public void Removes_replacement_char() => Assert.DoesNotContain("\uFFFD", PdfSanitizer.Clean("a\uFFFDb"));
    [Fact] public void Removes_middle_dot() => Assert.Equal("a b", PdfSanitizer.Clean("a·b"));
    [Fact] public void Collapses_whitespace() => Assert.Equal("a b", PdfSanitizer.Clean("a   b"));
    [Fact] public void Normalizes_smart_quotes() => Assert.Equal("\"hi\"", PdfSanitizer.Clean("“hi”"));
    [Fact] public void Null_safe() => Assert.Equal("", PdfSanitizer.Clean(null));
}
