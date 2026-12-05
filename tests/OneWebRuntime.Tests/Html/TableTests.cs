using System.Linq;
using RecursiveAI.OneWebRuntime.Dom;
using RecursiveAI.OneWebRuntime.Html;
using Xunit;

namespace RecursiveAI.OneWebRuntime.Tests.HtmlBehaviour;

public sealed class TableTests
{
    private static string Ids(HTMLCollection c) => string.Join(",", Enumerable.Range(0, (int)c.Length).Select(i => c[(uint)i]!.Id));

    private const string Table = "<table id=t><caption id=cap></caption><tfoot id=tf><tr id=f1></tr></tfoot><tbody id=b1><tr id=r1><td id=c1></td><th id=c2></th></tr><tr id=r2></tr></tbody><tr id=direct></tr><thead id=th><tr id=h1></tr></thead></table>";

    [Fact]
    public void Rows_are_ordered_head_body_foot_and_indexes_follow()
    {
        var (d, _, _) = HtmlFixture.Make(Table);
        var t = d.Get<HTMLTableElement>("t");
        Assert.Equal("h1,r1,r2,direct,f1", Ids(t.Rows));
        Assert.Equal(2, d.Get<HTMLTableRowElement>("r2").RowIndex);
        Assert.Equal(1, d.Get<HTMLTableRowElement>("r2").SectionRowIndex);
        Assert.Equal(0, d.Get<HTMLTableRowElement>("h1").SectionRowIndex);
        Assert.Equal(1, d.Get<HTMLTableCellElement>("c2").CellIndex);
        Assert.Equal("b1,", Ids(t.TBodies)); // the parser wraps the stray tr in an implied tbody
        Assert.Same(d.GetElementById("cap"), t.Caption);
        Assert.Same(d.GetElementById("th"), t.THead);
        Assert.Same(d.GetElementById("tf"), t.TFoot);
    }

    [Fact]
    public void InsertRow_and_DeleteRow_follow_the_index_rules()
    {
        var (d, _, _) = HtmlFixture.Make(Table + "<table id=empty></table>");
        var t = d.Get<HTMLTableElement>("t");
        var made = t.InsertRow(-1);
        Assert.Same(d.GetElementById("tf"), made.ParentNode);
        var mid = t.InsertRow(1);
        Assert.Same(d.GetElementById("b1"), mid.ParentNode);
        Assert.Same(mid, t.Rows[1]);
        Assert.Throws<WebDomException>(() => t.InsertRow(99));
        Assert.Throws<WebDomException>(() => t.DeleteRow(99));
        t.DeleteRow(1);
        Assert.Equal(6u, t.Rows.Length);
        t.DeleteRow(-1);
        Assert.Equal(5u, t.Rows.Length);

        var empty = d.Get<HTMLTableElement>("empty");
        empty.DeleteRow(-1);
        var row = empty.InsertRow(-1);
        Assert.Equal("tbody", ((Element)row.ParentNode!).LocalName);
        Assert.Same(empty, ((Element)row.ParentNode!).ParentNode);
    }

    [Fact]
    public void Create_and_delete_sections_place_them_per_spec()
    {
        var (d, _, _) = HtmlFixture.Make("<table id=t><colgroup></colgroup><tbody id=b></tbody></table>");
        var t = d.Get<HTMLTableElement>("t");
        var head = t.CreateTHead();
        Assert.Same(head, t.CreateTHead());
        Assert.Equal("colgroup", ((Element)t.FirstChild!).LocalName);
        Assert.Same(head, t.FirstChild!.NextSibling);
        var cap = t.CreateCaption();
        Assert.Same(cap, t.FirstChild);
        var foot = t.CreateTFoot();
        Assert.Same(foot, t.LastChild);
        var body = t.CreateTBody();
        Assert.Same(d.GetElementById("b")!.NextSibling, body);
        t.DeleteTHead();
        Assert.Null(t.THead);
        Assert.Throws<WebDomException>(() => t.THead = (HTMLTableSectionElement)foot);
        t.THead = (HTMLTableSectionElement)d.CreateElement("thead");
        Assert.NotNull(t.THead);
    }

    [Fact]
    public void Row_cells_insert_and_delete()
    {
        var (d, _, _) = HtmlFixture.Make(Table);
        var r = d.Get<HTMLTableRowElement>("r1");
        var cell = r.InsertCell(1);
        Assert.Equal("td", cell.LocalName);
        Assert.Same(cell, r.Cells[1]);
        Assert.Throws<WebDomException>(() => r.InsertCell(7));
        r.DeleteCell(-1);
        Assert.Equal(2u, r.Cells.Length);
        var section = d.Get<HTMLTableSectionElement>("b1");
        Assert.Equal(2u, section.Rows.Length);
        section.InsertRow(0);
        Assert.Equal(3u, section.Rows.Length);
    }

    [Fact]
    public void Object_is_listed_and_barred_from_validation()
    {
        var (d, _, _) = HtmlFixture.Make("<form id=f><object id=o name=x></object></form>");
        var o = d.Get<HTMLObjectElement>("o");
        Assert.Same(d.GetElementById("f"), o.Form);
        Assert.False(o.WillValidate);
        Assert.True(o.CheckValidity());
        o.SetCustomValidity("no");
        Assert.True(o.CheckValidity());
        Assert.Null(o.ContentDocument);
        Assert.Equal(1u, d.Get<HTMLFormElement>("f").Length);
    }
}
