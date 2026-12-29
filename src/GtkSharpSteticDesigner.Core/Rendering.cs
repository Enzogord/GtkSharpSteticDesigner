using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Threading;
using System.Threading.Tasks;

namespace GtkSharpSteticDesigner.Core
{
	/// <summary>The sets of made up data of a preview.</summary>
	public static class PreviewSets
	{
		public const string Usual = "usual data", LongTexts = "long texts", Empty = "no data", Everything = "everything visible and enabled";
		public static IReadOnlyList<string> All { get; } = new[] { Usual, LongTexts, Empty, Everything };
	}

	public sealed class RenderRequest
	{
		public string SteticFile;
		public string View;
		/// <summary>The markup of the view if it has not been saved yet. An empty string means it is taken from the file.</summary>
		public string Markup = "";
		/// <summary>The element to show: tabs are switched and expanders are opened for it.</summary>
		public string Reveal = "";
		public bool ShowHidden;
		/// <summary>Draw the empty slots of containers. They do not exist in the running program.</summary>
		public bool ShowEmpty;
		/// <summary>The control class whose own property values are needed. The view is not drawn in this case.</summary>
		public string Describe = "";
		/// <summary>A Gtk.IconSize: pictures of all stock icons are needed in this size. The view is not drawn in this case.</summary>
		public string IconSize = "";
		/// <summary>One of PreviewSets: the view is shown as a window with such data.</summary>
		public string Preview = "";
		/// <summary>Only a picture of the preview, without a window.</summary>
		public bool PreviewPicture;
		/// <summary>Where to put the window of the preview, int.MinValue leaves it to the system.</summary>
		public int PreviewLeft = int.MinValue;
		/// <summary>The control libraries if they are not the ones listed in the file.</summary>
		public IReadOnlyList<string> Libraries = new string[0];
		/// <summary>Current markup of the library views that differ from the built library, by class name.</summary>
		public IReadOnlyDictionary<string, string> ChangedViews = new Dictionary<string, string>();

		public void Write(BinaryWriter writer)
		{
			writer.Write(SteticFile);
			writer.Write(View);
			writer.Write(Markup);
			writer.Write(Reveal);
			writer.Write(ShowHidden);
			writer.Write(ShowEmpty);
			writer.Write(Describe);
			writer.Write(IconSize);
			writer.Write(Preview);
			writer.Write(PreviewPicture);
			writer.Write(PreviewLeft);
			writer.Write(Libraries.Count);
			foreach(var library in Libraries)
				writer.Write(library);
			writer.Write(ChangedViews.Count);
			foreach(var pair in ChangedViews) {
				writer.Write(pair.Key);
				writer.Write(pair.Value);
			}
			writer.Flush();
		}

		public static RenderRequest Read(BinaryReader reader)
		{
			var result = new RenderRequest {
				SteticFile = reader.ReadString(), View = reader.ReadString(), Markup = reader.ReadString(), Reveal = reader.ReadString(), ShowHidden = reader.ReadBoolean(), ShowEmpty = reader.ReadBoolean(),
				Describe = reader.ReadString(), IconSize = reader.ReadString(), Preview = reader.ReadString(), PreviewPicture = reader.ReadBoolean(), PreviewLeft = reader.ReadInt32()
			};
			var libraries = new string[reader.ReadInt32()];
			for(int i = 0; i < libraries.Length; i++)
				libraries[i] = reader.ReadString();
			var changed = new Dictionary<string, string>();
			for(int i = reader.ReadInt32(); i > 0; i--)
				changed.Add(reader.ReadString(), reader.ReadString());
			result.Libraries = libraries;
			result.ChangedViews = changed;
			return result;
		}
	}

	/// <summary>The position of an element in the picture, in pixels.</summary>
	public struct ElementBounds
	{
		public string Id;
		public int X, Y, Width, Height;

		public bool Contains(double x, double y) => x >= X && y >= Y && x < X + Width && y < Y + Height;
	}

	public sealed class RenderResult
	{
		/// <summary>Empty if the view has been drawn.</summary>
		public string Error = "";
		public byte[] Png = new byte[0];
		public int Width, Height;
		/// <summary>The size of the picture itself. An open menu can reach beyond the view.</summary>
		public int ImageWidth, ImageHeight;
		/// <summary>The view cannot be drawn smaller than this, its contents would not fit.</summary>
		public int MinWidth, MinHeight;
		/// <summary>Visible elements: outer ones first, then nested ones.</summary>
		public List<ElementBounds> Elements = new List<ElementBounds>();
		public List<string> Problems = new List<string>();
		public Dictionary<string, string> Defaults = new Dictionary<string, string>();
		/// <summary>Stock icons and the icons of the project, as png files.</summary>
		public Dictionary<string, byte[]> Icons = new Dictionary<string, byte[]>();

		public void Write(BinaryWriter writer)
		{
			writer.Write(Error);
			writer.Write(Png.Length);
			writer.Write(Png);
			writer.Write(Width);
			writer.Write(Height);
			writer.Write(ImageWidth);
			writer.Write(ImageHeight);
			writer.Write(MinWidth);
			writer.Write(MinHeight);
			writer.Write(Elements.Count);
			foreach(var e in Elements) {
				writer.Write(e.Id);
				writer.Write(e.X);
				writer.Write(e.Y);
				writer.Write(e.Width);
				writer.Write(e.Height);
			}
			writer.Write(Problems.Count);
			foreach(var problem in Problems)
				writer.Write(problem);
			writer.Write(Defaults.Count);
			foreach(var pair in Defaults) {
				writer.Write(pair.Key);
				writer.Write(pair.Value);
			}
			writer.Write(Icons.Count);
			foreach(var pair in Icons) {
				writer.Write(pair.Key);
				writer.Write(pair.Value.Length);
				writer.Write(pair.Value);
			}
			writer.Flush();
		}

		public static RenderResult Read(BinaryReader reader)
		{
			var result = new RenderResult { Error = reader.ReadString() };
			result.Png = reader.ReadBytes(reader.ReadInt32());
			result.Width = reader.ReadInt32();
			result.Height = reader.ReadInt32();
			result.ImageWidth = reader.ReadInt32();
			result.ImageHeight = reader.ReadInt32();
			result.MinWidth = reader.ReadInt32();
			result.MinHeight = reader.ReadInt32();
			for(int i = reader.ReadInt32(); i > 0; i--)
				result.Elements.Add(new ElementBounds { Id = reader.ReadString(), X = reader.ReadInt32(), Y = reader.ReadInt32(), Width = reader.ReadInt32(), Height = reader.ReadInt32() });
			for(int i = reader.ReadInt32(); i > 0; i--)
				result.Problems.Add(reader.ReadString());
			for(int i = reader.ReadInt32(); i > 0; i--)
				result.Defaults.Add(reader.ReadString(), reader.ReadString());
			for(int i = reader.ReadInt32(); i > 0; i--)
				result.Icons.Add(reader.ReadString(), reader.ReadBytes(reader.ReadInt32()));
			return result;
		}

		/// <summary>The innermost element under a point.</summary>
		public string ElementAt(double x, double y)
		{
			string found = null;
			foreach(var element in Elements)
				if(element.Contains(x, y))
					found = element.Id;
			return found;
		}
	}

	/// <summary>
	/// Keeps a separate process with GTK#. A crashing control takes down only that process,
	/// and the next request starts it again.
	/// </summary>
	/// <summary>The window of a preview: a render process of its own that lives until the window is closed.</summary>
	public sealed class PreviewProcess : IDisposable
	{
		private readonly object gate = new object();
		private Process process;
		private bool disposed;

		public bool IsShown
		{
			get {
				lock(gate)
					return process != null && !process.HasExited;
			}
		}

		/// <summary>Closes the previous window and shows a new one. Returns why it could not be shown, or an empty string.</summary>
		public string Show(string executable, RenderRequest request, int timeoutMilliseconds = 60000)
		{
			lock(gate) {
				Stop();
				if(disposed)
					return "";
				try {
					var start = new ProcessStartInfo(executable) {
						UseShellExecute = false, CreateNoWindow = true, RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true
					};
					// This process shows a real window, so it keeps the screen scale of GTK
					start.EnvironmentVariables["STETIC_PREVIEW_WINDOW"] = "1";
					var current = process = Process.Start(start);
					current.ErrorDataReceived += (s, e) => { };
					current.BeginErrorReadLine();
					var work = Task.Run(() => {
						request.Write(new BinaryWriter(current.StandardInput.BaseStream));
						return RenderResult.Read(new BinaryReader(current.StandardOutput.BaseStream));
					});
					if(work.Wait(timeoutMilliseconds))
						return work.Result.Error;
					work.ContinueWith(t => t.Exception, TaskContinuationOptions.OnlyOnFaulted);
					Stop();
					return "The preview was not shown in the allotted time";
				} catch(Exception ex) {
					Stop();
					return "The preview process has exited: " + ex.GetBaseException().Message;
				}
			}
		}

		private void Stop()
		{
			if(process == null)
				return;
			try {
				if(!process.HasExited)
					process.Kill();
			} catch(Exception ex) when(ex is InvalidOperationException || ex is System.ComponentModel.Win32Exception) {
				// The window has just been closed
			}
			process.Dispose();
			process = null;
		}

		public void Dispose()
		{
			lock(gate) {
				disposed = true;
				Stop();
			}
		}
	}

	public sealed class RenderClient : IDisposable
	{
		private readonly string executable;
		private readonly int timeout;
		private readonly SemaphoreSlim turn = new SemaphoreSlim(1);
		private readonly object gate = new object();
		private Process process;
		private bool disposed;

		public string Executable => executable;
		/// <summary>The process is started anew when it takes more: libraries of controls may lose memory, and it is a 32-bit one.</summary>
		public long MemoryLimit { get; set; } = 1L << 30;

		public RenderClient(string executable, int timeoutMilliseconds = 60000)
		{
			this.executable = executable;
			timeout = timeoutMilliseconds;
		}

		/// <summary>
		/// Requests wait for their turn without holding a thread. One that has become obsolete by then is not drawn, and its result is null.
		/// </summary>
		public async Task<RenderResult> RenderAsync(RenderRequest request, Func<bool> isObsolete = null)
		{
			await turn.WaitAsync().ConfigureAwait(false);
			try {
				return isObsolete?.Invoke() == true ? null : await Task.Run(() => Render(request)).ConfigureAwait(false);
			} finally {
				turn.Release();
			}
		}

		public RenderResult Render(RenderRequest request)
		{
			lock(gate) {
				if(disposed)
					return new RenderResult { Error = "Rendering has been stopped" };
				try {
					process?.Refresh();
					if(process == null || process.HasExited || process.PrivateMemorySize64 > MemoryLimit)
						Start();
					var current = process;
					var work = Task.Run(() => {
						request.Write(new BinaryWriter(current.StandardInput.BaseStream));
						return RenderResult.Read(new BinaryReader(current.StandardOutput.BaseStream));
					});
					if(work.Wait(timeout))
						return work.Result;
					work.ContinueWith(t => t.Exception, TaskContinuationOptions.OnlyOnFaulted);
					Stop();
					return new RenderResult { Error = "The view was not drawn in the allotted time" };
				} catch(Exception ex) {
					Stop();
					return new RenderResult { Error = "The rendering process has exited: " + ex.GetBaseException().Message };
				}
			}
		}

		/// <summary>A restart is needed after the project is rebuilt, to pick up the new libraries.</summary>
		public void Restart()
		{
			lock(gate)
				Stop();
		}

		private void Start()
		{
			Stop();
			process = Process.Start(new ProcessStartInfo(executable) {
				UseShellExecute = false, CreateNoWindow = true, RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true
			});
			process.ErrorDataReceived += (s, e) => { };
			process.BeginErrorReadLine();
		}

		private void Stop()
		{
			if(process == null)
				return;
			try {
				if(!process.HasExited)
					process.Kill();
			} catch(InvalidOperationException) {
			}
			process.Dispose();
			process = null;
		}

		public void Dispose()
		{
			lock(gate) {
				disposed = true;
				Stop();
			}
		}
	}
}
