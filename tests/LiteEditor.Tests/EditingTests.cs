using System.Windows;
using System.Windows.Media;
using LiteEditor.Controls;
using LiteEditor.Imaging;
using LiteEditor.Models;
using static LiteEditor.Tests.TestImages;

namespace LiteEditor.Tests;

public class EditingTests
{
    private static CanvasDocument Blank(int width = 1000, int height = 500) => new("c", CanvasState.Blank(width, height));

    // ---- Document ----

    [Fact]
    public void Rotating_an_opened_photo_turns_the_canvas_too()
    {
        var document = CanvasDocument.FromPhoto(NoisePhoto(300, 200));
        document.RotateQuarter(clockwise: true);
        Assert.Equal((200, 300), (document.State.Width, document.State.Height));
        Assert.Equal(document.State.Bounds, Rounded(document.Target!.Bounds));

        document.RotateQuarter(clockwise: false);
        Assert.Equal((300, 200), (document.State.Width, document.State.Height));
    }

    [Fact]
    public void Rotating_a_photo_in_a_collage_leaves_the_canvas_alone()
    {
        var document = Blank();
        document.AddPhotos([NoisePhoto(300, 200), NoisePhoto(100, 100)]);
        document.RotateQuarter(clockwise: true);
        Assert.Equal((1000, 500), (document.State.Width, document.State.Height));
        Assert.Equal(90, document.Target!.Rotation);
    }

    [Fact]
    public void Several_photos_are_laid_out_without_overlapping()
    {
        var document = Blank();
        document.AddPhotos([.. Enumerable.Range(0, 5).Select(i => NoisePhoto(900, 700, i))]);

        var bounds = document.State.Layers.Select(l => l.Bounds).ToList();
        Assert.All(bounds, b => Assert.True(Rect.Inflate(document.State.Bounds, 1, 1).Contains(b)));
        for (var i = 0; i < bounds.Count; i++)
            for (var j = i + 1; j < bounds.Count; j++)
            {
                var overlap = Rect.Intersect(bounds[i], bounds[j]);
                Assert.True(overlap.IsEmpty || overlap.Width < 1.01 || overlap.Height < 1.01);
            }
    }

    [Fact]
    public void Undo_and_redo_step_through_edits()
    {
        var document = Blank();
        var empty = document.State;
        document.AddPhotos([NoisePhoto(100, 100)]);
        document.LayerRotation = 45;
        var rotated = document.State;

        document.Undo();
        Assert.Equal(0, document.Target!.Rotation);
        document.Undo();
        Assert.Same(empty, document.State);
        Assert.False(document.CanUndo);

        document.Redo();
        document.Redo();
        Assert.Same(rotated, document.State);
        Assert.False(document.CanRedo);
    }

    [Fact]
    public void Unsaved_work_is_tracked_through_export_and_undo()
    {
        var opened = CanvasDocument.FromPhoto(NoisePhoto(10, 10));
        Assert.False(opened.HasUnsavedWork);

        var document = Blank();
        document.CanvasWidth = 700;
        Assert.False(document.HasUnsavedWork); // nothing worth keeping on an empty canvas

        document.AddPhotos([NoisePhoto(100, 100)]);
        Assert.True(document.HasUnsavedWork);
        document.MarkExported(document.State);
        Assert.False(document.HasUnsavedWork);
        document.LayerRotation = 10;
        Assert.True(document.HasUnsavedWork);
        document.Undo();
        Assert.False(document.HasUnsavedWork);
    }

    [Fact]
    public void Pasting_between_canvases_keeps_rotation_and_original_pixels()
    {
        var source = Blank();
        source.AddPhotos([NoisePhoto(900, 300)]);
        source.LayerRotation = 30;
        var copied = source.Target!;

        var target = Blank(200, 200);
        target.PasteLayer(copied, 1);
        target.PasteLayer(copied, 2);

        Assert.Equal(2, target.State.Layers.Count);
        Assert.Equal(3, target.State.Layers.Append(copied).Select(l => l.Id).Distinct().Count());
        Assert.All(target.State.Layers, l =>
        {
            Assert.Same(((PhotoLayer)copied).Source, ((PhotoLayer)l).Source);
            Assert.Equal(30, l.Rotation);
            Assert.True(l.Bounds.Width <= 201 && l.Bounds.Height <= 201);
            Assert.True(target.State.Bounds.Contains(l.Center));
        });
    }

    [Fact]
    public void Fit_canvas_to_photos_wraps_a_rotated_photo()
    {
        var document = CanvasDocument.FromPhoto(NoisePhoto(300, 200));
        document.FitCanvasToContents();
        Assert.Equal((300, 200), (document.State.Width, document.State.Height));

        document.LayerRotation = 45;
        document.FitCanvasToContents();
        Assert.Equal((354, 354), (document.State.Width, document.State.Height));
    }

    [Fact]
    public void Reordering_changes_which_photo_is_on_top()
    {
        var document = Blank();
        document.AddPhotos([NoisePhoto(50, 50)]);
        var first = document.Target!;
        document.AddPhotos([NoisePhoto(50, 50)]);
        document.Select(first);

        document.Reorder(1);
        Assert.Equal(first.Id, document.State.Layers[^1].Id);
        document.Reorder(1);
        document.Reorder(-1);
        Assert.Equal(first.Id, document.State.Layers[0].Id);
    }

    [Theory]
    [InlineData(double.NaN)]
    [InlineData(double.PositiveInfinity)]
    [InlineData(-50)]
    [InlineData(0)]
    public void Nonsense_sizes_do_not_break_a_photo(double value)
    {
        var document = Blank();
        document.AddPhotos([NoisePhoto(100, 50)]);
        document.LayerWidth = value;
        document.LayerRotation = value;
        var size = document.Target!.Size;
        Assert.True(double.IsFinite(size.Width) && size.Width >= 8 && size.Height >= 8);
        Assert.Equal(2, size.Width / size.Height, 6);
        Assert.True(double.IsFinite(document.Target.Rotation));
    }

    // ---- Workspace ----

    [Fact]
    public void Several_canvases_can_be_open_and_closed()
    {
        var workspace = new Workspace();
        var a = workspace.NewCanvas();
        var b = workspace.NewCanvas();
        var c = workspace.NewCanvas();
        Assert.Equal(3, workspace.Documents.Select(d => d.Name).Distinct().Count());
        Assert.Same(c, workspace.Active);

        workspace.Cycle(1);
        Assert.Same(a, workspace.Active);
        workspace.Cycle(-1);
        workspace.Close(c);
        Assert.Same(b, workspace.Active);
        workspace.Close(a);
        Assert.Same(b, workspace.Active);
        workspace.Close(b);
        Assert.Null(workspace.Active);
    }

    // ---- Mouse ----

    private static void WithSurface(CanvasDocument? document, Action<EditorSurface> test)
    {
        Exception? failure = null;
        var thread = new Thread(() =>
        {
            try
            {
                var surface = new EditorSurface { Document = document };
                surface.Measure(new Size(800, 600));
                surface.Arrange(new Rect(0, 0, 800, 600));
                test(surface);
            }
            catch (Exception ex) { failure = ex; }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();
        if (failure != null) System.Runtime.ExceptionServices.ExceptionDispatchInfo.Throw(failure);
    }

    [Fact]
    public void Double_click_asks_for_a_new_canvas_only_when_none_is_open()
    {
        var requests = 0;
        WithSurface(null, s =>
        {
            s.NewCanvasRequested += (_, _) => requests++;
            s.PointerDown(new Point(400, 300), 1);
            s.PointerUp();
            s.PointerDown(new Point(400, 300), 2);
        });
        Assert.Equal(1, requests);

        var document = Blank();
        document.AddPhotos([NoisePhoto(100, 100)]);
        WithSurface(document, s =>
        {
            s.NewCanvasRequested += (_, _) => requests++;
            s.PointerDown(s.ToScreen(new Point(500, 250)), 2);
            s.PointerUp();
            s.PointerDown(s.ToScreen(new Point(100, 100)), 2); // empty part of the canvas
            s.PointerUp();
            s.PointerDown(new Point(40, 40), 2); // around the canvas
            s.PointerUp();
        });
        Assert.Equal(1, requests);
    }

    [Fact]
    public void Dragging_moves_a_photo_as_one_undo_step()
    {
        var document = Blank();
        document.AddPhotos([NoisePhoto(100, 100)]);
        var before = document.State;
        WithSurface(document, s =>
        {
            s.PointerDown(s.ToScreen(new Point(500, 250)), 1);
            s.PointerMove(s.ToScreen(new Point(550, 260)), false);
            s.PointerMove(s.ToScreen(new Point(620, 290)), false);
            s.PointerUp();
        });
        Assert.Equal(new Point(620, 290), document.Target!.Center);
        document.Undo();
        Assert.Same(before, document.State);
    }

    [Fact]
    public void Cancelled_drag_changes_nothing()
    {
        var document = Blank();
        document.AddPhotos([NoisePhoto(100, 100)]);
        var before = document.State;
        WithSurface(document, s =>
        {
            s.PointerDown(s.ToScreen(new Point(500, 250)), 1);
            s.PointerMove(s.ToScreen(new Point(620, 290)), false);
            s.CancelDrag();
        });
        Assert.Same(before, document.State);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(40)]
    public void Dragging_a_corner_resizes_around_the_opposite_corner(double rotation)
    {
        var document = Blank();
        document.AddPhotos([NoisePhoto(200, 100)]);
        document.LayerRotation = rotation;
        var old = document.Target!.Corners;
        WithSurface(document, s =>
        {
            s.PointerDown(s.ToScreen(old[2]), 1);
            s.PointerMove(s.ToScreen(old[0] + (old[2] - old[0]) * 1.5), false);
            s.PointerUp();
        });
        Assert.Equal(300, document.Target!.Size.Width, 3);
        Assert.Equal(150, document.Target.Size.Height, 3);
        Assert.True((document.Target.Corners[0] - old[0]).Length < 0.001);
    }

    [Fact]
    public void Dragging_the_rotate_handle_rotates_and_snaps()
    {
        var document = Blank();
        document.AddPhotos([NoisePhoto(200, 100)]);
        var center = document.Target!.Center;
        WithSurface(document, s =>
        {
            s.PointerDown(s.RotateHandle(document.Target), 1);
            s.PointerMove(s.ToScreen(center + new Vector(200, -200)), false);
            Assert.Equal(45, document.Target.Rotation, 1);
            s.PointerMove(s.ToScreen(center + new Vector(200, 3)), false);
            Assert.Equal(90, document.Target.Rotation); // close to a quarter turn
            s.PointerMove(s.ToScreen(center + new Vector(200, -90)), true);
            Assert.Equal(60, document.Target.Rotation); // Shift: 15° steps
            s.PointerUp();
        });
    }

    // ---- Snapping and guides ----

    [Fact]
    public void Dragged_photos_snap_to_the_canvas_and_each_other()
    {
        var document = Blank();
        document.AddPhotos([NoisePhoto(100, 100)]);
        document.LayerX = 300;
        document.LayerY = 100;
        document.AddPhotos([NoisePhoto(200, 80)]);
        var start = document.Target!.Center;

        void DragTo(EditorSurface s, double left, double top, bool snap)
        {
            s.PointerDown(s.ToScreen(document.Target!.Center), 1);
            s.PointerMove(s.ToScreen(new Point(left + 100, top + 40)), false, snap);
            s.PointerUp();
        }

        WithSurface(document, s =>
        {
            DragTo(s, 404, 97, snap: true); // beside the other photo, tops nearly level
            Assert.Equal(new Point(400, 100), document.Target!.Bounds.TopLeft);
            DragTo(s, 404, 97, snap: false); // Ctrl held
            Assert.Equal(new Point(404, 97), document.Target!.Bounds.TopLeft);
            DragTo(s, 5, 414, snap: true); // bottom-left corner of the canvas
            Assert.Equal(new Point(0, 420), document.Target!.Bounds.TopLeft);
            DragTo(s, 397, 213, snap: true); // centre of the canvas
            Assert.Equal(new Point(500, 250), document.Target!.Center);
        });
    }

    [Fact]
    public void Clicking_a_photo_near_a_snap_line_does_not_move_it()
    {
        var document = Blank();
        document.AddPhotos([NoisePhoto(100, 100)]);
        document.LayerX = 3;
        var before = document.State;
        WithSurface(document, s =>
        {
            var p = s.ToScreen(document.Target!.Center);
            s.PointerDown(p, 1);
            s.PointerMove(p + new Vector(1, 0), false, snap: true);
            s.PointerUp();
        });
        Assert.Same(before, document.State);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(90)]
    public void Resizing_snaps_the_dragged_corner_and_keeps_proportions(double rotation)
    {
        var document = Blank();
        document.AddPhotos([NoisePhoto(200, 100)]);
        document.LayerRotation = rotation;
        document.Apply(document.State with { Guides = [new Guide(true, 700)] });
        var corners = document.Target!.Corners;
        var corner = Array.FindIndex(corners, c => c.X > 500 && c.Y > 250);
        var anchor = corners[(corner + 2) % 4];
        WithSurface(document, s =>
        {
            var diagonal = corners[corner] - anchor;
            s.PointerDown(s.ToScreen(corners[corner]), 1);
            s.PointerMove(s.ToScreen(anchor + diagonal * ((696 - anchor.X) / diagonal.X)), false, snap: true);
            s.PointerUp();
        });
        Assert.Equal(700, document.Target!.Bounds.Right, 6);
        Assert.Equal(2, document.Target.Size.Width / document.Target.Size.Height, 6);
        Assert.True((document.Target.Corners[(corner + 2) % 4] - anchor).Length < 1e-6);
    }

    [Fact]
    public void Guides_are_dragged_from_the_rulers_moved_and_removed()
    {
        var document = Blank();
        var requests = 0;
        WithSurface(document, s =>
        {
            s.NewCanvasRequested += (_, _) => requests++;
            s.PointerDown(new Point(400, 10), 1); // top ruler: horizontal guide
            s.PointerMove(s.ToScreen(new Point(300, 120)), false);
            s.PointerUp();
            s.PointerDown(new Point(10, 300), 1); // left ruler: vertical guide
            s.PointerMove(s.ToScreen(new Point(333.3, 200)), false);
            s.PointerUp();
            Assert.Equal([new Guide(false, 120), new Guide(true, 333)], document.State.Guides);

            s.PointerDown(s.ToScreen(new Point(333, 400)), 1);
            s.PointerMove(s.ToScreen(new Point(498, 400)), false, snap: true); // canvas centre
            s.PointerUp();
            Assert.Contains(new Guide(true, 500), document.State.Guides);

            s.PointerDown(s.ToScreen(new Point(700, 120)), 1);
            s.PointerMove(new Point(400, 5), false); // back onto the ruler
            s.PointerUp();
            Assert.Equal([new Guide(true, 500)], document.State.Guides);

            document.Undo();
            Assert.Equal(2, document.State.Guides.Count);

            s.PointerDown(new Point(400, 10), 2); // a double-click on a ruler does nothing
            s.PointerUp();
            Assert.Equal(2, document.State.Guides.Count);
        });
        Assert.Equal(0, requests);
    }

    [Fact]
    public void Hidden_guides_do_not_attract_photos()
    {
        var document = Blank();
        document.AddPhotos([NoisePhoto(100, 100)]);
        document.Apply(document.State with { Guides = [new Guide(true, 600)] });
        WithSurface(document, s =>
        {
            s.ShowRulers = false;
            s.PointerDown(s.ToScreen(document.Target!.Center), 1);
            s.PointerMove(s.ToScreen(new Point(654, 180)), false, snap: true);
            s.PointerUp();
            Assert.Equal(604, document.Target!.Bounds.Left);
        });
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Guides_stay_on_the_same_part_of_a_photo_that_is_turned(bool clockwise)
    {
        var document = CanvasDocument.FromPhoto(NoisePhoto(300, 200));
        document.Apply(document.State with { Guides = [new Guide(true, 50), new Guide(false, 20)] });
        document.RotateQuarter(clockwise);
        Assert.Equal(
            clockwise ? [new Guide(false, 50), new Guide(true, 180)] : [new Guide(false, 250), new Guide(true, 20)],
            document.State.Guides);
        document.RotateQuarter(!clockwise);
        Assert.Equal([new Guide(true, 50), new Guide(false, 20)], document.State.Guides);
    }

    [Theory]
    [InlineData(1, 100, 10)]
    [InlineData(0.59, 200, 10)]
    [InlineData(0.1, 1000, 10)]
    [InlineData(32, 2, 2)]
    [InlineData(100, 1, 1)]
    public void Ruler_scale_uses_round_whole_numbers(double zoom, double step, int parts) =>
        Assert.Equal((step, parts), Rulers.ChooseScale(zoom));

    private static Rect Rounded(Rect r) =>
        new(Math.Round(r.X, 6), Math.Round(r.Y, 6), Math.Round(r.Width, 6), Math.Round(r.Height, 6));
}
