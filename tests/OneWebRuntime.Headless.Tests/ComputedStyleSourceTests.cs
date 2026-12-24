using System.Linq;
using Xunit;

namespace RecursiveAI.OneWebRuntime.Headless.Tests;

// getComputedStyle on a rendered document, wherever its styles are computed: after changes, linked sheets, frames and shadow trees.
public sealed class ComputedStyleSourceTests
{
    [Fact]
    public void Computed_styles_follow_the_document_its_frames_and_its_shadow_trees()
    {
        var files = new MapResolver();
        files.Add("/a.css", "p { color: red } p::before { content: \"b\" }", "text/css");
        files.Add("/b.css", "p { color: lime }", "text/css");
        using HeadlessPage page = Pages.Open(files, """
            <!doctype html><link rel=stylesheet href=a.css><body><p id=p>x</p><div id=n style="display:none"><i id=c>y</i></div><div id=h></div>
            <iframe id=f srcdoc="<style>b { color: navy }</style><b>z</b>"></iframe><script>
            onload = () => {
              const out = [], read = (e, name, pseudo) => out.push(getComputedStyle(e, pseudo).getPropertyValue(name));
              document.body.offsetWidth;
              read(p, 'color'); read(p, 'content', '::before'); read(n, 'display'); read(c, 'display');
              p.style.color = 'blue'; read(p, 'color'); p.removeAttribute('style');
              CSS.registerProperty({ name: '--len', syntax: '<length>', inherits: false, initialValue: '7px' }); read(p, '--len');
              read(f.contentDocument.querySelector('b'), 'color');
              const root = h.attachShadow({ mode: 'open' });
              root.innerHTML = '<style>span { color: teal }</style><span>s</span>'; read(root.querySelector('span'), 'color');
              const gone = document.createElement('p'); read(gone, 'color');
              const link = document.head.appendChild(Object.assign(document.createElement('link'), { rel: 'stylesheet', href: 'b.css' }));
              link.onload = () => { read(p, 'color'); console.log(out.join('|')); };
            };
            </script>
            """);
        page.RunUntilIdle();
        Assert.Equal(
            "rgb(255, 0, 0)|\"b\"|none|inline|rgb(0, 0, 255)|7px|rgb(0, 0, 128)|rgb(0, 128, 128)||rgb(0, 255, 0)",
            string.Join("|", page.Console.Select(m => m.Text)));
    }
}
