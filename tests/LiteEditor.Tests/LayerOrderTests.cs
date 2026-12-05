using LiteEditor.Controls;
using LiteEditor.Models;
using static LiteEditor.Tests.TestImages;

namespace LiteEditor.Tests;

/// <summary>Changing which layers are in front, as dragging in the list of layers does.</summary>
public class LayerOrderTests
{
    private static (CanvasDocument Document, Guid[] Ids) ThreePhotos()
    {
        var document = new CanvasDocument("c", CanvasState.Blank(400, 300));
        document.AddPhotos([NoisePhoto(50, 50), NoisePhoto(50, 50), NoisePhoto(50, 50)]);
        return (document, [.. document.State.Layers.Select(l => l.Id)]);
    }

    private static Guid[] Order(CanvasDocument document) => [.. document.State.Layers.Select(l => l.Id)];

    [Fact]
    public void A_layer_can_be_put_anywhere_in_one_step_that_can_be_undone()
    {
        var (document, ids) = ThreePhotos();

        document.MoveLayer(ids[0], 2);
        Assert.Equal([ids[1], ids[2], ids[0]], Order(document));

        document.MoveLayer(ids[2], 0);
        Assert.Equal([ids[2], ids[1], ids[0]], Order(document));

        document.Undo();
        Assert.Equal([ids[1], ids[2], ids[0]], Order(document));
        document.Undo();
        Assert.Equal(ids, Order(document));
    }

    [Fact]
    public void Moving_a_layer_to_where_it_is_or_past_the_ends_adds_nothing_to_undo()
    {
        var (document, ids) = ThreePhotos();
        var before = document.State;

        document.MoveLayer(ids[1], 1);
        Assert.Same(before, document.State);

        document.MoveLayer(ids[0], 99);
        Assert.Equal([ids[1], ids[2], ids[0]], Order(document));
        document.MoveLayer(Guid.NewGuid(), 0);
        Assert.Equal([ids[1], ids[2], ids[0]], Order(document));
    }

    [Fact]
    public void Moving_a_layer_keeps_it_selected()
    {
        var (document, ids) = ThreePhotos();
        document.Select(document.State.Layers[0]);
        document.MoveLayer(ids[0], 2);
        Assert.Equal(ids[0], document.SelectedLayer?.Id);
    }

    // The list shows the front first: with three layers, row 0 is layer 2 and row 2 is layer 0.
    // Gaps are numbered from 0 above the first row to 3 below the last.
    [Theory]
    [InlineData(2, 0, 2)] // the back layer dragged to the top goes to the front
    [InlineData(0, 3, 0)] // the front layer dragged to the bottom goes to the back
    [InlineData(0, 2, 1)] // between the second and third rows
    [InlineData(2, 1, 1)]
    public void Dropping_a_row_in_a_gap_puts_the_layer_there(int row, int gap, int layer) =>
        Assert.Equal(layer, LayersPanel.Destination(3, row, gap));

    [Theory]
    [InlineData(1, 1)] // just above itself
    [InlineData(1, 2)] // just below itself
    [InlineData(-1, 0)] // a row that is gone
    [InlineData(0, 4)] // past the end
    public void Dropping_a_row_next_to_itself_changes_nothing(int row, int gap) =>
        Assert.Null(LayersPanel.Destination(3, row, gap));
}
