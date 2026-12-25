using System.Collections.Generic;
using RecursiveAI.OneHtml;
using RecursiveAI.OneHtml.Mutation;

namespace RecursiveAI.OneWebRuntime.Dom;

// The "already started" flag of script elements (HTML §4.12.1). It is kept for every document, with or without script, because an element keeps
// it when it is adopted or cloned into another document: a script that must not run stays so after a page takes it out of foreign markup.
internal sealed partial class DomHost
{
    private HashSet<ulong>? _startedScripts;
    // No window ever showed this document (createHTMLDocument, DOMParser and the like): scripting is disabled in it.
    private bool _windowless;

    internal bool ScriptStarted(MutableNode script) => _startedScripts?.Contains(script.Key) == true;

    internal void SetScriptStarted(MutableNode script) => (_startedScripts ??= []).Add(script.Key);

    private static bool IsHtmlScript(MutableNode node) =>
        node.Kind == NodeKind.Element && node.LocalName == "script" && node.Namespace == ElementNamespace.Html;

    // HTML "prepare the script element" where scripting is disabled: a connected script with something to run of a known type becomes "already
    // started" and then nothing happens. One that is empty, unconnected (template contents) or a data block stays as it was.
    private void PrepareWithoutScripting(MutableNode script)
    {
        if (_windowless && IsHtmlScript(script) && script.IsConnected && (script.HasAttribute("src") || script.TextContent.Length != 0)
            && Html.ScriptElements.DetermineKind(script) != Html.ScriptElements.ScriptKind.None)
        {
            SetScriptStarted(script);
        }
    }

    // A windowless document that comes with a tree (a parser's or a clone's) has had no insertion steps for it.
    private void PrepareParsedScripts(MutableNode root)
    {
        for (MutableNode n = root; !n.IsNull; n = NextInTree(n, root))
        {
            PrepareWithoutScripting(n);
            if (n.Kind == NodeKind.Element && n.ShadowRoot is { IsNull: false } shadow)
            {
                PrepareParsedScripts(shadow);
            }
        }
    }

    // DOM "clone" of a whole document: no hooks see it, because the copy's document did not exist while it was made. The two trees have the same
    // shape, template contents and cloned shadow roots included, so they are walked side by side and the flag goes where it was.
    internal void CopyStartedScripts(DomHost source, MutableNode sourceRoot, MutableNode copyRoot)
    {
        if (source._startedScripts is not { Count: > 0 })
        {
            return;
        }

        var pairs = new Stack<(MutableNode Source, MutableNode Copy)>();
        pairs.Push((sourceRoot, copyRoot));
        while (pairs.TryPop(out var pair))
        {
            (MutableNode from, MutableNode to) = pair;
            if (source.ScriptStarted(from))
            {
                SetScriptStarted(to);
            }

            if (to.Kind == NodeKind.Element)
            {
                if (to.ShadowRoot is { IsNull: false } shadow)
                {
                    pairs.Push((from.ShadowRoot, shadow));
                }

                if (to.Namespace == ElementNamespace.Html && to.LocalName == "template" && !to.TemplateContent.IsNull)
                {
                    pairs.Push((from.TemplateContent, to.TemplateContent));
                }
            }

            for (MutableNode child = from.FirstChild, copy = to.FirstChild; !copy.IsNull; child = child.NextSibling, copy = copy.NextSibling)
            {
                pairs.Push((child, copy));
            }
        }
    }

    // HTML §13.4: the fragment parser's scripts are "already started", those in template contents too. Template contents are not descendants of
    // their template (HTML §4.12.3), so no insertion steps reach them.
    internal void MarkParsedTemplates(MutableNode root)
    {
        var pending = new Stack<MutableNode>();
        pending.Push(root);
        while (pending.TryPop(out MutableNode tree))
        {
            for (MutableNode n = tree; !n.IsNull; n = NextInTree(n, tree))
            {
                if (IsHtmlScript(n))
                {
                    SetScriptStarted(n);
                }

                if (n.Kind == NodeKind.Element)
                {
                    if (n.ShadowRoot is { IsNull: false } shadow)
                    {
                        pending.Push(shadow);
                    }

                    if (IsHtmlTemplate(n) && !n.TemplateContent.IsNull)
                    {
                        pending.Push(n.TemplateContent);
                    }
                }
            }
        }
    }

    private static bool IsHtmlTemplate(MutableNode node) => node.Namespace == ElementNamespace.Html && node.LocalName == "template";

    private sealed class TemplateHooks(DomHost owner) : MutationHooks
    {
        public override void InsertionSteps(MutableNode inserted)
        {
            if (MarkupFragments.InsertingParsedFragment && IsHtmlTemplate(inserted) && !inserted.TemplateContent.IsNull)
            {
                owner.MarkParsedTemplates(inserted.TemplateContent);
            }
        }

        // DOM "clone" of a template copies its contents, and no cloning steps reach the copies in them.
        public override void CloningSteps(MutableNode copy, MutableNode source, bool subtree)
        {
            if (IsHtmlTemplate(copy) && !copy.TemplateContent.IsNull && source.Document is { } from && For(from) is { } host)
            {
                owner.CopyStartedScripts(host, source.TemplateContent, copy.TemplateContent);
            }
        }
    }

    private sealed class ScriptHooks(DomHost owner) : MutationHooks
    {
        public override void InsertionSteps(MutableNode inserted)
        {
            // HTML §13.4: the fragment parser's scripts are "already started" wherever they are.
            if (MarkupFragments.InsertingParsedFragment && IsHtmlScript(inserted))
            {
                owner.SetScriptStarted(inserted);
            }
            else
            {
                owner.PrepareWithoutScripting(inserted);
            }
        }

        public override void ChildrenChangedSteps(MutableNode parent) => owner.PrepareWithoutScripting(parent);

        public override void AttributeChangeSteps(MutableNode element, string localName, AttributeNamespace ns, string? oldValue, string? value)
        {
            if (localName == "src" && value is not null)
            {
                owner.PrepareWithoutScripting(element);
            }
        }

        public override void NodeAdopted(MutableNode oldNode, MutableNode newNode)
        {
            if (oldNode.Document is { } oldDocument && For(oldDocument) is { } oldHost && oldHost._startedScripts?.Remove(oldNode.Key) == true)
            {
                owner.SetScriptStarted(newNode);
            }
        }

        // DOM "clone" copies the flag (HTML §4.12.1, the script element's cloning steps).
        public override void CloningSteps(MutableNode copy, MutableNode source, bool subtree)
        {
            if (source.Document is { } from && For(from) is { } host && host.ScriptStarted(source))
            {
                owner.SetScriptStarted(copy);
            }
        }
    }
}
