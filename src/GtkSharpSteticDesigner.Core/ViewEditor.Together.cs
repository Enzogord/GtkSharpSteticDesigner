using System;
using System.Collections.Generic;
using System.Linq;

namespace GtkSharpSteticDesigner.Core
{
	/// <summary>Several edits as one step of undo.</summary>
	public sealed partial class ViewEditor
	{
		private string lastTask, lastMarkup;
		private int lastCount;
		private bool grouping;

		/// <summary>The newest step of undo belongs to this task (to any task if null), and nothing has been edited since then.</summary>
		public bool IsLast(string task) => lastTask != null && (task == null || task == lastTask) && undo.Count == lastCount && redo.Count == 0 && Root.OuterXml == lastMarkup;

		/// <summary>
		/// Makes all edits or none of them. They are undone together, also with the previous edits of the same task if nobody has edited the view in between.
		/// </summary>
		public T Together<T>(string task, Func<T> edit)
		{
			bool continues = IsLast(task);
			string before = Root.OuterXml;
			string[] undoBefore = undo.ToArray(), redoBefore = redo.ToArray();
			try {
				grouping = true;
				T result = edit();
				grouping = false;
				Restore(undo, undoBefore);
				if(Root.OuterXml == before) {
					Restore(redo, redoBefore);
					return result;
				}
				if(!continues)
					undo.Push(before);
				redo.Clear();
				lastTask = task;
				lastCount = undo.Count;
				lastMarkup = Root.OuterXml;
				Trim();
				return result;
			} catch {
				grouping = false;
				if(Root.OuterXml != before)
					view.Replace(before);
				names.Return(before);
				Restore(undo, undoBefore);
				Restore(redo, redoBefore);
				throw;
			}
		}

		/// <summary>ToArray of a stack begins with its top.</summary>
		private static void Restore(Stack<string> stack, string[] items)
		{
			stack.Clear();
			foreach(var item in items.Reverse())
				stack.Push(item);
		}
	}
}
