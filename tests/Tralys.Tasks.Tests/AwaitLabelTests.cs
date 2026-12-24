namespace Tralys.Tasks.Tests;

public class AwaitLabelTests
{
    [Test]
    public async Task A_label_interns_by_name()
    {
        var first = AwaitLabel.Create("Test.Interned");
        var second = AwaitLabel.Create("Test.Interned");

        await Assert.That(second.Index).IsEqualTo(first.Index);
    }

    [Test]
    public async Task An_unassigned_label_reads_as_unlabelled_rather_than_valid()
    {
        await Assert.That(default(AwaitLabel).IsValid).IsFalse();
        await Assert.That(default(AwaitLabel).OrUnlabeled).IsEqualTo(AwaitLabel.Unlabeled);
        await Assert.That(default(AwaitLabel).Name).IsEqualTo(AwaitLabel.Unlabeled.Name);

        await Assert.That(AwaitLabel.Unlabeled.IsValid).IsTrue();
        await Assert.That(AwaitLabel.Overflow.IsValid).IsTrue();
    }

    // A host keeps one array over every label, so two on one place would be counted as one.
    [Test]
    [NotInParallel]
    public async Task Every_label_has_a_place_of_its_own_and_one_never_assigned_reads_as_unlabelled()
    {
        var before = AwaitLabel.Count;
        var added = AwaitLabel.Create("Test.PlaceA");
        int[] places =
        [
            AwaitLabel.Unlabeled.Index,
            AwaitLabel.Overflow.Index,
            AwaitLabel.MaxLabels,
            added.Index,
            AwaitLabel.Create("Test.PlaceB").Index,
        ];

        await Assert.That(places).HasDistinctItems();
        await Assert.That(places).All(place => place < AwaitLabel.IndexCount);
        // Any test may have made the first label; had it Unlabeled's place, this one would land one lower.
        await Assert.That(added.Index).IsGreaterThan(before);
        await Assert.That(default(AwaitLabel).Index).IsEqualTo(AwaitLabel.Unlabeled.Index);
    }

    // The Overflow fold is untestable: the intern table is process-wide, so filling it folds every other suite's labels too.
    [Test]
    public async Task The_intern_table_keeps_headroom_under_its_cap()
    {
        await Assert.That(AwaitLabel.Count).IsLessThan(AwaitLabel.MaxLabels);
    }
}
