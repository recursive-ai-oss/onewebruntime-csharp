using System.Text;

namespace RecursiveAI.OneWebRuntime.Bench;

/// <summary>The documents and scripts of the rows: generated here, so both engines get the same bytes.</summary>
internal static class Corpus
{
    /// <summary>A document of about 100 KB: sections of list items with links, labels, attributes and classes, the shape of a content page.</summary>
    public static string Html(int minimumLength = 100_000)
    {
        var sb = new StringBuilder(minimumLength + 1024);
        sb.Append("<!DOCTYPE html><html><head><meta charset=\"utf-8\"><title>Bench page</title></head><body><main id=\"main\">\n");
        int item = 0;
        for (int section = 0; sb.Length < minimumLength; section++)
        {
            sb.Append("<div class=\"section s").Append(section % 4).Append("\" id=\"s").Append(section).Append("\"><h2>Section ").Append(section).Append("</h2>\n<ul>\n");
            for (int i = 0; i < 8; i++, item++)
            {
                sb.Append("<li class=\"item k").Append(item % 7).Append("\" data-k=\"").Append(item).Append("\"><a href=\"/p/").Append(item)
                    .Append("\" title=\"Item ").Append(item).Append("\">Item ").Append(item).Append("</a> <span class=\"label\" data-k=\"").Append(item)
                    .Append("\">label ").Append(item % 13).Append("</span> <em>text &amp; more</em></li>\n");
            }

            sb.Append("</ul></div>\n");
        }

        sb.Append("</main></body></html>");
        return sb.ToString();
    }

    /// <summary>A row: its name and a script defining <c>run()</c>, which returns a number the two engines must agree on.</summary>
    public sealed record Row(string Name, string Script);

    public static readonly Row[] Rows =
    [
        new("ParseScript", """
            function run() {
              const d = new DOMParser().parseFromString(HTML, 'text/html');
              return d.body.getElementsByTagName('li').length;
            }
            """),
        new("QuerySelectorAll", """
            function run() {
              let n = 0;
              for (let i = 0; i < 20; i++) {
                n += document.querySelectorAll('li.item > a').length;
                n += document.querySelectorAll('span.label[data-k]').length;
                n += document.querySelectorAll('div.section:nth-child(odd) li.k3').length;
                n += document.querySelectorAll('#s5 .item').length;
              }
              return n;
            }
            """),
        new("CreateElements10k", """
            function run() {
              const root = document.createElement('div');
              document.body.appendChild(root);
              for (let i = 0; i < 10000; i++) {
                const e = document.createElement('span');
                e.textContent = 'x' + i;
                root.appendChild(e);
              }
              return root.childNodes.length;
            }
            """),
        new("InnerHtml", """
            function run() {
              const c = document.createElement('div');
              document.body.appendChild(c);
              let h = '';
              for (let i = 0; i < 500; i++) h += '<p class="r' + (i % 5) + '" data-i="' + i + '">row <b>' + i + '</b></p>';
              let n = 0;
              for (let k = 0; k < 10; k++) {
                c.innerHTML = h;
                n += c.innerHTML.length;
              }
              return n + c.childNodes.length;
            }
            """),
        new("AttributesAndClassList", """
            function run() {
              const els = document.querySelectorAll('li.item');
              let n = 0;
              for (let r = 0; r < 5; r++) {
                for (let i = 0; i < els.length; i++) {
                  const e = els[i];
                  e.setAttribute('data-n', String(i));
                  e.classList.add('hot');
                  e.classList.toggle('k1');
                  if (e.getAttribute('data-n') !== String(i)) throw new Error('attribute');
                  if (e.classList.contains('hot')) n++;
                  e.classList.remove('hot');
                  e.removeAttribute('data-n');
                }
              }
              return n;
            }
            """),
        new("Events10k", """
            function run() {
              const parent = document.createElement('div');
              let n = 0;
              parent.addEventListener('ping', () => { n++; });
              const targets = [];
              for (let i = 0; i < 100; i++) {
                const e = document.createElement('div');
                e.addEventListener('ping', () => { n++; });
                parent.appendChild(e);
                targets.push(e);
              }
              for (let i = 0; i < 10000; i++) targets[i % 100].dispatchEvent(new Event('ping', { bubbles: true }));
              return n;
            }
            """),
        new("TextContentWalk", """
            function run() {
              let n = 0;
              (function walk(node) {
                for (let c = node.firstChild; c; c = c.nextSibling) {
                  if (c.nodeType === 3) n += c.nodeValue.length; else walk(c);
                }
              })(document.body);
              return n + document.body.textContent.length;
            }
            """),
        new("TemplateRender", """
            function run() {
              const root = document.createElement('div');
              document.body.appendChild(root);
              const rows = [];
              for (let i = 0; i < 300; i++) {
                const tr = document.createElement('div');
                tr.className = 'row';
                const a = document.createElement('span');
                a.className = 'id';
                const b = document.createElement('span');
                b.className = 'label';
                const btn = document.createElement('button');
                btn.addEventListener('click', () => {});
                tr.append(a, b, btn);
                root.appendChild(tr);
                rows.push([a, b, btn]);
              }
              for (let r = 0; r < 20; r++) {
                for (let i = 0; i < rows.length; i++) {
                  const [a, b, btn] = rows[i];
                  a.textContent = String(i + r);
                  b.textContent = 'item ' + ((i * 7 + r) % 50);
                  btn.setAttribute('data-sel', (i + r) % 3 === 0 ? '1' : '0');
                  btn.classList.toggle('on', (i + r) % 2 === 0);
                }
              }
              return root.querySelectorAll('.on').length;
            }
            """),
    ];
}
