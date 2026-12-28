using Tralys.Tasks.Testing;

namespace Tralys.Tasks.Tests;

public class AwaitLabelFieldsTests
{
    [Test]
    public async Task A_shared_a_malformed_an_unreadable_and_one_label_too_many_are_each_an_offence()
    {
        var found = AwaitLabelFields.Violations(
            [typeof(AwaitLabelFieldsTests).Assembly],
            budget: 1
        );

        await Assert.That(found.Count(static line => line.Contains("'Test.Shared'"))).IsEqualTo(1);
        await Assert.That(found.Count(static line => line.Contains("'Trailing.'"))).IsEqualTo(1);
        await Assert
            .That(found.Count(static line => line.Contains(nameof(Generic<>))))
            .IsEqualTo(1);
        await Assert.That(found.Count(static line => line.Contains("budget of 1"))).IsEqualTo(1);
    }

    private static class First
    {
        private static readonly AwaitLabel Label = AwaitLabel.Create("Test.Shared");
    }

    private static class Second
    {
        private static readonly AwaitLabel Label = AwaitLabel.Create("Test.Shared");
        private static readonly AwaitLabel Malformed = AwaitLabel.Create("Trailing.");
    }

    private static class Generic<T>
    {
        private static readonly AwaitLabel Label = AwaitLabel.Create("Test.Generic");
    }
}
