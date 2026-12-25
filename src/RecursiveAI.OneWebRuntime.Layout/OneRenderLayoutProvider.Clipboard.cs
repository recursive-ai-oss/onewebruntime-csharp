using System.Collections.Generic;
using System.Linq;
using OneRender.Interaction;
using RecursiveAI.OneWebRuntime.Events;

namespace RecursiveAI.OneWebRuntime.Layout;

public sealed partial class OneRenderLayoutProvider : IEngineClipboard
{
    IEngineClipboardData? IEngineClipboard.DataOf(object engineEvent) =>
        engineEvent is OneRender.Interaction.ClipboardEvent { ClipboardData: { } data } ? new EngineData(data) : null;

    private sealed class EngineData(OneRender.Interaction.DataTransfer data) : IEngineClipboardData
    {
        public IEnumerable<(string Type, string Data)> Read() => data.Types.Where(t => t != "Files").Select(t => (t, data.GetData(t)));

        public void Write(IEnumerable<(string Type, string Data)> strings)
        {
            data.ClearData();
            foreach ((string type, string text) in strings)
            {
                data.SetData(type, text);
            }
        }
    }
}
