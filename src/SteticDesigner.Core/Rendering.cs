using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Threading.Tasks;

namespace SteticDesigner.Core
{
	public sealed class RenderRequest
	{
		public string SteticFile;
		public string View;
		/// <summary>Разметка вида, если она ещё не сохранена. Пустая строка: взять из файла.</summary>
		public string Markup = "";
		/// <summary>Элемент, который нужно показать: ради него открываются вкладки и раскрываются панели.</summary>
		public string Reveal = "";
		public bool ShowHidden;
		/// <summary>Рисовать пустые места контейнеров. В работающей программе их нет.</summary>
		public bool ShowEmpty;
		/// <summary>Класс контрола, собственные значения свойств которого нужны. Вид при этом не рисуется.</summary>
		public string Describe = "";

		public void Write(BinaryWriter writer)
		{
			writer.Write(SteticFile);
			writer.Write(View);
			writer.Write(Markup);
			writer.Write(Reveal);
			writer.Write(ShowHidden);
			writer.Write(ShowEmpty);
			writer.Write(Describe);
			writer.Flush();
		}

		public static RenderRequest Read(BinaryReader reader) => new RenderRequest {
			SteticFile = reader.ReadString(), View = reader.ReadString(), Markup = reader.ReadString(), Reveal = reader.ReadString(), ShowHidden = reader.ReadBoolean(), ShowEmpty = reader.ReadBoolean(),
			Describe = reader.ReadString()
		};
	}

	/// <summary>Место элемента на картинке, в пикселях.</summary>
	public struct ElementBounds
	{
		public string Id;
		public int X, Y, Width, Height;

		public bool Contains(double x, double y) => x >= X && y >= Y && x < X + Width && y < Y + Height;
	}

	public sealed class RenderResult
	{
		/// <summary>Пусто, если вид нарисован.</summary>
		public string Error = "";
		public byte[] Png = new byte[0];
		public int Width, Height;
		/// <summary>Видимые элементы: сначала внешние, затем вложенные.</summary>
		public List<ElementBounds> Elements = new List<ElementBounds>();
		public List<string> Problems = new List<string>();
		public Dictionary<string, string> Defaults = new Dictionary<string, string>();

		public void Write(BinaryWriter writer)
		{
			writer.Write(Error);
			writer.Write(Png.Length);
			writer.Write(Png);
			writer.Write(Width);
			writer.Write(Height);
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
			writer.Flush();
		}

		public static RenderResult Read(BinaryReader reader)
		{
			var result = new RenderResult { Error = reader.ReadString() };
			result.Png = reader.ReadBytes(reader.ReadInt32());
			result.Width = reader.ReadInt32();
			result.Height = reader.ReadInt32();
			for(int i = reader.ReadInt32(); i > 0; i--)
				result.Elements.Add(new ElementBounds { Id = reader.ReadString(), X = reader.ReadInt32(), Y = reader.ReadInt32(), Width = reader.ReadInt32(), Height = reader.ReadInt32() });
			for(int i = reader.ReadInt32(); i > 0; i--)
				result.Problems.Add(reader.ReadString());
			for(int i = reader.ReadInt32(); i > 0; i--)
				result.Defaults.Add(reader.ReadString(), reader.ReadString());
			return result;
		}

		/// <summary>Самый вложенный элемент под точкой.</summary>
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
	/// Держит отдельный процесс с GTK#. Сбой контрола роняет только этот процесс,
	/// следующий запрос запускает его заново.
	/// </summary>
	public sealed class RenderClient : IDisposable
	{
		private readonly string executable;
		private readonly int timeout;
		private readonly object gate = new object();
		private Process process;
		private bool disposed;

		public RenderClient(string executable, int timeoutMilliseconds = 60000)
		{
			this.executable = executable;
			timeout = timeoutMilliseconds;
		}

		public Task<RenderResult> RenderAsync(RenderRequest request) => Task.Run(() => Render(request));

		public RenderResult Render(RenderRequest request)
		{
			lock(gate) {
				if(disposed)
					return new RenderResult { Error = "Отрисовка остановлена" };
				try {
					if(process == null || process.HasExited)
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
					return new RenderResult { Error = "Вид не нарисован за отведённое время" };
				} catch(Exception ex) {
					Stop();
					return new RenderResult { Error = "Процесс отрисовки завершился: " + ex.GetBaseException().Message };
				}
			}
		}

		/// <summary>Перезапуск нужен после пересборки проекта, чтобы взять новые библиотеки.</summary>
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
