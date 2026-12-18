using System.Collections.ObjectModel;
using System.Collections.Specialized;
using Omnishelf.App.ViewModels;
using Xunit;

namespace Omnishelf.App.Tests;

/// <summary>The library rows are updated in place so tiles that stay keep their view (and focus).</summary>
public sealed class SyncListTests
{
    private sealed record Item(int Id);

    [Fact]
    public void Ends_equal_to_wanted_for_any_reorder_add_or_remove()
    {
        var pool = Enumerable.Range(0, 12).Select(i => new Item(i)).ToArray();
        var random = new Random(7);
        for (var round = 0; round < 500; round++)
        {
            var before = pool.Where(_ => random.Next(2) == 0).OrderBy(_ => random.Next()).ToList();
            var wanted = pool.Where(_ => random.Next(2) == 0).OrderBy(_ => random.Next()).ToList();
            var target = new ObservableCollection<Item>(before);

            LibraryViewModel.SyncList(target, wanted);

            Assert.Equal(wanted, target);
        }
    }

    [Fact]
    public void Items_that_stay_are_never_removed_and_re_added()
    {
        var a = new Item(1);
        var b = new Item(2);
        var c = new Item(3);
        var d = new Item(4);
        var target = new ObservableCollection<Item>([a, b, c]);
        var removed = new List<Item>();
        target.CollectionChanged += (_, e) =>
        {
            if (e.Action is NotifyCollectionChangedAction.Remove or NotifyCollectionChangedAction.Reset)
            {
                removed.AddRange(e.OldItems?.Cast<Item>() ?? []);
            }
        };

        LibraryViewModel.SyncList(target, [c, a, d]);

        Assert.Equal([c, a, d], target);
        Assert.Equal([b], removed);
    }

    [Fact]
    public void Unchanged_rows_raise_no_change()
    {
        var items = new[] { new Item(1), new Item(2) };
        var target = new ObservableCollection<Item>(items);
        var changes = 0;
        target.CollectionChanged += (_, _) => changes++;

        LibraryViewModel.SyncList(target, items);

        Assert.Equal(0, changes);
    }
}
