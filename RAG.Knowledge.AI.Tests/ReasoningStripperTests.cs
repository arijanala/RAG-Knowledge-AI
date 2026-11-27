using RAG.Knowledge.AI.Infrastructure.OpenCode;
using Xunit;

namespace RAG.Knowledge.AI.Tests;

public class ReasoningStripperTests
{
    [Fact] public void Strips_wrapped_think_block()
        => Assert.Equal("hello", ReasoningStripper.Strip("<think>reasoning...</think>\n\nhello"));

    [Fact] public void Strips_orphan_closing_think_keeps_after()
        => Assert.Equal("hello", ReasoningStripper.Strip("Okay, the user wants...\nFinal decision.\n</think>\n\nhello"));

    [Fact] public void Strips_unclosed_think()
        => Assert.Equal("hello", ReasoningStripper.Strip("hello <think>still reasoning"));

    [Fact] public void Keeps_final_answer_after_marker()
        => Assert.Equal("hello", ReasoningStripper.Strip("reasoning...\nFinal Answer: hello"));

    [Fact] public void Empty_returns_empty()
        => Assert.Equal("", ReasoningStripper.Strip("   "));
}
