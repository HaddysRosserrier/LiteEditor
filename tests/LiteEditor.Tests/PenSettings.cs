namespace LiteEditor.Tests;

/// <summary>
/// Tests that use the pen. Its colour and width are kept between pens, like in the app, so these
/// tests must not run at the same time as each other.
/// </summary>
[CollectionDefinition(Name)]
public sealed class PenSettings
{
    public const string Name = "Pen settings";
}
