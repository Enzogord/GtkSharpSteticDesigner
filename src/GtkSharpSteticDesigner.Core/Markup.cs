using System;
using System.Collections.Generic;
using System.Linq;
using System.Xml;

namespace GtkSharpSteticDesigner.Core
{
	/// <summary>Reads and edits the XML of a view with the indentation Stetic uses.</summary>
	public static class Markup
	{
		public static IEnumerable<XmlElement> Elements(this XmlElement parent, string name) => parent.ChildNodes.OfType<XmlElement>().Where(e => e.LocalName == name);
		public static string Id(this XmlElement widget) => widget.GetAttribute("id");
		public static string Class(this XmlElement widget) => widget.GetAttribute("class");
		public static XmlElement Property(this XmlElement owner, string name) => owner.Elements("property").FirstOrDefault(p => p.GetAttribute("name") == name);
		public static string Value(this XmlElement owner, string name) => owner.Property(name)?.InnerText;
		public static bool Same(string a, string b) => string.Equals(a, b, StringComparison.Ordinal);

		/// <summary>All controls of a view including the view itself.</summary>
		public static IEnumerable<XmlElement> Widgets(XmlElement widget) =>
			new[] { widget }.Concat(widget.Elements("child").Where(c => c["widget"] != null).SelectMany(c => Widgets(c["widget"])));

		public static XmlElement New(XmlElement near, string name, params string[] attributes)
		{
			var element = near.OwnerDocument.CreateElement(name);
			for(int i = 0; i < attributes.Length; i += 2)
				element.SetAttribute(attributes[i], attributes[i + 1]);
			return element;
		}

		public static XmlElement NewProperty(XmlElement near, string name, string value, bool translatable = false)
		{
			var property = New(near, "property", "name", name);
			if(translatable)
				property.SetAttribute("translatable", "yes");
			if(!string.IsNullOrEmpty(value))
				property.InnerText = value;
			return property;
		}

		private static int Depth(XmlNode element)
		{
			int depth = 0;
			for(var parent = element.ParentNode as XmlElement; parent != null; parent = parent.ParentNode as XmlElement)
				depth++;
			return depth;
		}

		private static XmlNode Space(XmlNode near, int depth) => near.OwnerDocument.CreateWhitespace("\n" + new string(' ', depth * 2));

		/// <summary>Inserts an element before the given sibling or at the end.</summary>
		public static void Insert(XmlElement parent, XmlElement element, XmlElement before)
		{
			int depth = Depth(parent) + 1;
			if(before != null) {
				parent.InsertBefore(element, before);
				parent.InsertAfter(Space(parent, depth), element);
			} else {
				var last = parent.ChildNodes.OfType<XmlElement>().LastOrDefault();
				if(last == null) {
					foreach(var space in parent.ChildNodes.OfType<XmlNode>().ToList())
						parent.RemoveChild(space);
					parent.AppendChild(Space(parent, depth));
					parent.AppendChild(element);
					parent.AppendChild(Space(parent, depth - 1));
				} else {
					parent.InsertAfter(element, last);
					parent.InsertBefore(Space(parent, depth), element);
				}
			}
			Indent(element, depth);
		}

		public static void InsertAfter(XmlElement parent, XmlElement element, XmlElement after)
		{
			var next = after == null ? parent.ChildNodes.OfType<XmlElement>().FirstOrDefault()
				: parent.ChildNodes.OfType<XmlElement>().SkipWhile(e => e != after).Skip(1).FirstOrDefault();
			Insert(parent, element, next);
		}

		public static void Remove(XmlElement element)
		{
			var parent = (XmlElement)element.ParentNode;
			if(element.PreviousSibling is XmlNode space && (space.NodeType == XmlNodeType.Whitespace || space.NodeType == XmlNodeType.SignificantWhitespace))
				parent.RemoveChild(space);
			parent.RemoveChild(element);
			if(!parent.ChildNodes.OfType<XmlElement>().Any())
				parent.IsEmpty = true;
		}

		/// <summary>Indentation inside a moved element. Property text is left alone.</summary>
		private static void Indent(XmlElement element, int depth)
		{
			var children = element.ChildNodes.OfType<XmlElement>().ToList();
			if(children.Count == 0)
				return;
			foreach(var space in element.ChildNodes.OfType<XmlNode>().Where(n => n.NodeType == XmlNodeType.Whitespace || n.NodeType == XmlNodeType.SignificantWhitespace).ToList())
				element.RemoveChild(space);
			foreach(var child in children) {
				element.InsertBefore(Space(element, depth + 1), child);
				Indent(child, depth + 1);
			}
			element.AppendChild(Space(element, depth));
		}
	}
}
