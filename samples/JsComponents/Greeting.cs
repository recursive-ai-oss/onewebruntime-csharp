using OneUI.Components;

namespace JsComponents;

/// <summary>
/// A OneUI component that script can use: the app defines it as the custom element <c>owr-greeting</c>, so <c>document.createElement('owr-greeting')</c>
/// makes a live component whose <c>name</c> attribute is its <see cref="Name"/>.
/// </summary>
public partial class Greeting
{
    /// <summary>Who is greeted; the element's <c>name</c> attribute.</summary>
    [Param]
    public partial string Name { get; set; }

    /// <summary>Creates the component with the greeting's default name.</summary>
    public Greeting()
    {
        Name = "world";
    }

    /// <summary>How often the button was pressed.</summary>
    [State]
    public partial int Waves { get; set; }

    private void Wave() => Waves++;
}
