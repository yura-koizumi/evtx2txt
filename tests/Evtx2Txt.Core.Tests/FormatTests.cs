using Shouldly;
using Xunit;

namespace Evtx2Txt.Core.Tests;

public sealed class FormatTests
{
    [Fact]
    public void ConsoleSafe_replaces_control_characters()
    {
        Format.ConsoleSafe("\u001b[31mred\u001b[0m\r\nnext\tx").ShouldBe(" [31mred [0m  next x");
        Format.ConsoleSafe(null).ShouldBe("");
    }
}
