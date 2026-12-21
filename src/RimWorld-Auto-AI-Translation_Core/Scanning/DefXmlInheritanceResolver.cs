using System;
using System.Collections.Generic;
using System.Linq;
using System.Xml;

namespace AutoTranslator_Core
{
    public sealed class DefXmlSourceDocument
    {
        public XmlDocument Document;
        public string SourceFile;
    }

    public sealed class ResolvedDefXmlNode
    {
        public XmlNode OriginalNode;
        public XmlNode ResolvedNode;
        public string SourceFile;
    }

    public static class DefXmlInheritanceResolver
    {
        public sealed class Index
        {
            private readonly Dictionary<string, SortedList<int, XmlNode>> _namedNodes;

            public Index() : this(null) { }

            internal Index(IEnumerable<string> duplicateListFields)
            {
                DuplicateListFields = duplicateListFields == null
                    ? null
                    : new HashSet<string>(duplicateListFields, StringComparer.Ordinal);
                _namedNodes = new Dictionary<string, SortedList<int, XmlNode>>(
                    DuplicateListFields != null ? StringComparer.Ordinal : StringComparer.OrdinalIgnoreCase);
            }

            public int Count => _namedNodes.Count;
            internal ISet<string> DuplicateListFields { get; }

            public void Add(XmlNode node) => Add(node, 0);

            internal void Add(XmlNode node, int loadOrder)
            {
                string name = GetAttribute(node, "Name").Trim();
                if (string.IsNullOrWhiteSpace(name)) return;
                if (!_namedNodes.TryGetValue(name, out var definitions))
                {
                    definitions = new SortedList<int, XmlNode>();
                    _namedNodes.Add(name, definitions);
                }
                if (DuplicateListFields == null || !definitions.ContainsKey(loadOrder))
                    definitions[loadOrder] = CloneIntoNewDocument(node);
            }

            public ResolvedDefXmlNode Resolve(
                XmlNode node,
                string sourceFile,
                Action<string> warning = null)
            {
                return Resolve(node, sourceFile, 0, warning);
            }

            internal ResolvedDefXmlNode Resolve(
                XmlNode node, string sourceFile, int loadOrder, Action<string> warning)
            {
                return new ResolvedDefXmlNode
                {
                    OriginalNode = node,
                    ResolvedNode = ResolveNode(
                        node, this, loadOrder, new HashSet<XmlNode>(), warning) ?? CloneIntoNewDocument(node),
                    SourceFile = sourceFile ?? string.Empty
                };
            }

            internal XmlNode FindParent(string name, int childLoadOrder, out int parentLoadOrder)
            {
                parentLoadOrder = childLoadOrder;
                if (!_namedNodes.TryGetValue(name, out var definitions)) return null;
                for (int i = definitions.Count - 1; i >= 0; i--)
                {
                    if (definitions.Keys[i] > childLoadOrder) continue;
                    parentLoadOrder = definitions.Keys[i];
                    return definitions.Values[i];
                }
                return null;
            }
        }

        public static Index CreateIndex()
        {
            return new Index();
        }

        public static List<ResolvedDefXmlNode> Resolve(
            IEnumerable<DefXmlSourceDocument> sourceDocuments,
            Action<string> warning = null)
        {
            List<DefXmlSourceDocument> documents = (sourceDocuments ?? Enumerable.Empty<DefXmlSourceDocument>())
                .Where(source => source != null && source.Document != null)
                .ToList();
            Index index = CreateIndex();

            foreach (DefXmlSourceDocument source in documents)
            {
                XmlElement root = source.Document.DocumentElement;
                if (root == null || !root.Name.Equals("Defs", StringComparison.OrdinalIgnoreCase)) continue;

                foreach (XmlNode node in ElementChildren(root))
                {
                    index.Add(node);
                }
            }

            var result = new List<ResolvedDefXmlNode>();
            foreach (DefXmlSourceDocument source in documents)
            {
                XmlElement root = source.Document.DocumentElement;
                if (root == null || !root.Name.Equals("Defs", StringComparison.OrdinalIgnoreCase)) continue;

                foreach (XmlNode node in ElementChildren(root))
                {
                    result.Add(index.Resolve(node, source.SourceFile, warning));
                }
            }

            return result;
        }

        public static string GetDirectChildText(XmlNode parent, string childName)
        {
            if (parent == null || string.IsNullOrWhiteSpace(childName)) return string.Empty;
            foreach (XmlNode child in ElementChildren(parent))
            {
                if (child.Name.Equals(childName, StringComparison.OrdinalIgnoreCase))
                {
                    return child.InnerText ?? string.Empty;
                }
            }
            return string.Empty;
        }

        private static XmlNode ResolveNode(
            XmlNode node,
            Index index,
            int loadOrder,
            HashSet<XmlNode> resolvingNodes,
            Action<string> warning)
        {
            if (node == null) return null;
            if (IsFalse(GetAttribute(node, "Inherit"))) return CloneIntoNewDocument(node);

            string parentName = GetAttribute(node, "ParentName");
            if (string.IsNullOrWhiteSpace(parentName)) return CloneIntoNewDocument(node);
            parentName = parentName.Trim();

            XmlNode parent = index.FindParent(parentName, loadOrder, out int parentLoadOrder);
            if (parent == null)
            {
                warning?.Invoke("Named XML parent was not found: " + parentName);
                return CloneIntoNewDocument(node);
            }

            if (!resolvingNodes.Add(parent))
            {
                warning?.Invoke("Named XML inheritance cycle detected at: " + parentName);
                return null;
            }

            XmlNode resolvedParent = ResolveNode(parent, index, parentLoadOrder, resolvingNodes, warning);
            resolvingNodes.Remove(parent);
            return resolvedParent == null ? null : MergeNodes(resolvedParent, node, index.DuplicateListFields);
        }

        private static XmlNode MergeNodes(XmlNode parent, XmlNode child, ISet<string> duplicateListFields)
        {
            if (parent == null) return CloneIntoNewDocument(child);
            if (child == null) return CloneIntoNewDocument(parent);
            if (IsFalse(GetAttribute(child, "Inherit"))) return CloneIntoNewDocument(child);

            XmlNode merged = CloneIntoNewDocument(parent);
            XmlDocument owner = merged.OwnerDocument;
            if (duplicateListFields != null) merged.Attributes?.RemoveAll();
            CopyAttributes(child, merged);

            StringComparison comparison = duplicateListFields != null
                ? StringComparison.Ordinal
                : StringComparison.OrdinalIgnoreCase;
            var childOrdinals = duplicateListFields == null
                ? new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase)
                : null;
            foreach (XmlNode childElement in ElementChildren(child))
            {
                if (childElement.Name.Equals("li", comparison) || duplicateListFields?.Contains(child.Name) == true)
                {
                    merged.AppendChild(owner.ImportNode(childElement, true));
                    continue;
                }

                int ordinal = 0;
                if (childOrdinals != null)
                {
                    childOrdinals.TryGetValue(childElement.Name, out ordinal);
                    childOrdinals[childElement.Name] = ordinal + 1;
                }
                XmlNode existing = ElementChildren(merged)
                    .Where(candidate => candidate.Name.Equals(childElement.Name, comparison))
                    .Skip(ordinal).FirstOrDefault();
                if (existing == null)
                {
                    merged.AppendChild(owner.ImportNode(childElement, true));
                    continue;
                }
                // An empty container retains its inherited children unless Inherit is disabled.
                bool canMergeChildren = ElementChildren(existing).Any() &&
                    (ElementChildren(childElement).Any() || (duplicateListFields != null &&
                        !childElement.ChildNodes.Cast<XmlNode>().Any(node =>
                            node.NodeType == XmlNodeType.Text || node.NodeType == XmlNodeType.CDATA)));
                XmlNode replacement = canMergeChildren
                    ? MergeNodes(existing, childElement, duplicateListFields)
                    : childElement;
                merged.ReplaceChild(owner.ImportNode(replacement, true), existing);
            }

            return merged;
        }

        private static XmlNode CloneIntoNewDocument(XmlNode node)
        {
            if (node == null) return null;
            XmlDocument document = new XmlDocument { XmlResolver = null };
            XmlNode clone = document.ImportNode(node, true);
            document.AppendChild(clone);
            return clone;
        }

        private static void CopyAttributes(XmlNode source, XmlNode destination)
        {
            if (source?.Attributes == null || destination?.Attributes == null) return;
            XmlDocument owner = destination.OwnerDocument;
            foreach (XmlAttribute attribute in source.Attributes)
            {
                XmlAttribute copy = owner.CreateAttribute(attribute.Name);
                copy.Value = attribute.Value;
                XmlAttribute existing = destination.Attributes[attribute.Name];
                if (existing != null) destination.Attributes.Remove(existing);
                destination.Attributes.Append(copy);
            }
        }

        private static IEnumerable<XmlNode> ElementChildren(XmlNode parent)
        {
            if (parent == null) yield break;
            foreach (XmlNode child in parent.ChildNodes)
            {
                if (child.NodeType == XmlNodeType.Element) yield return child;
            }
        }

        private static string GetAttribute(XmlNode node, string name)
        {
            if (node?.Attributes == null) return string.Empty;
            XmlAttribute attribute = node.Attributes[name];
            return attribute?.Value ?? string.Empty;
        }

        private static bool IsFalse(string value)
        {
            return string.Equals(value, "false", StringComparison.OrdinalIgnoreCase) || value == "0";
        }
    }
}
