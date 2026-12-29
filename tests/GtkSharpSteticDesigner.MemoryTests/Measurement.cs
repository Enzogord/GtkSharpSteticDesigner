using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using NUnit.Framework;

namespace GtkSharpSteticDesigner.MemoryTests
{
	/// <summary>What a process takes after a number of repeats. Memory is in kilobytes.</summary>
	public sealed class Sample
	{
		public int Repeat;
		public double Private, Virtual, Managed, Handles, Gdi, User, Threads;

		[DllImport("user32.dll")]
		private static extern int GetGuiResources(IntPtr process, int kind);

		/// <summary>The managed heap is known only for this process, and it is collected before that.</summary>
		public static Sample Of(Process process, int repeat, bool isOwn)
		{
			double managed = 0;
			if(isOwn) {
				Collect();
				managed = GC.GetTotalMemory(false) / 1024.0;
			}
			process.Refresh();
			return new Sample {
				Repeat = repeat, Managed = managed, Private = process.PrivateMemorySize64 / 1024.0, Virtual = process.VirtualMemorySize64 / 1024.0,
				Handles = process.HandleCount, Threads = process.Threads.Count, Gdi = GetGuiResources(process.Handle, 0), User = GetGuiResources(process.Handle, 1)
			};
		}

		public static void Collect()
		{
			for(int i = 0; i < 2; i++) {
				GC.Collect();
				GC.WaitForPendingFinalizers();
			}
			GC.Collect();
		}
	}

	/// <summary>
	/// The samples of one scenario. Every process grows while it warms up, so only the slope after that tells whether something is lost, not the size.
	/// </summary>
	public sealed class Measurement
	{
		public const int WarmUp = 50;
		/// <summary>The pool may add up to one thread per processor at any time.</summary>
		private static readonly int PoolSpread = Environment.ProcessorCount;
		private readonly string name;
		private readonly List<Sample> samples = new List<Sample>();

		public Measurement(string name) => this.name = name;

		public IReadOnlyList<Sample> Samples => samples;
		public Sample First => samples.First();
		public Sample Last => samples.Last();

		/// <summary>The long runs give the numbers for a report, the short ones only notice a big loss. Set STETIC_MEMORY=full for the long ones.</summary>
		public static bool IsFull => Environment.GetEnvironmentVariable("STETIC_MEMORY") == "full";
		public static int Repeats(int few, int many) => IsFull ? many : few;

		public static void OnlyFull()
		{
			if(!IsFull)
				Assert.Ignore("A long run, set STETIC_MEMORY=full");
		}

		/// <summary>Repeats the action and takes a sample after the warm-up and then after every step.</summary>
		public static Measurement Run(string name, int repeats, Action<int> action, Func<Process> process = null, int warmUp = WarmUp, int step = 50, Action settle = null)
		{
			var result = new Measurement(name);
			using(var own = Process.GetCurrentProcess()) {
				void Take(int repeat)
				{
					settle?.Invoke();
					result.Add(Sample.Of(process?.Invoke() ?? own, repeat, process == null));
				}
				for(int i = 0; i < warmUp; i++)
					action(i);
				Take(0);
				for(int i = 1; i <= repeats; i++) {
					action(warmUp + i);
					if(i % step == 0 || i == repeats)
						Take(i);
				}
			}
			result.Report();
			return result;
		}

		public void Add(Sample sample) => samples.Add(sample);

		/// <summary>The growth per repeat: the median of the slopes between all pairs of samples, so a single odd sample does not matter.</summary>
		public double Slope(Func<Sample, double> value) => Slope(samples, value);

		/// <summary>The same without the first half: a cache that fills up is not a leak.</summary>
		public double LateSlope(Func<Sample, double> value) => Slope(samples.Skip(samples.Count / 2).ToList(), value);

		private static double Slope(IReadOnlyList<Sample> list, Func<Sample, double> value)
		{
			var slopes = list.SelectMany((a, i) => list.Skip(i + 1).Select(b => (value(b) - value(a)) / (b.Repeat - a.Repeat))).OrderBy(s => s).ToList();
			return slopes.Count == 0 ? 0 : (slopes[(slopes.Count - 1) / 2] + slopes[slopes.Count / 2]) / 2;
		}

		private static readonly KeyValuePair<string, Func<Sample, double>>[] values = {
			Value("private KB", s => s.Private), Value("virtual KB", s => s.Virtual), Value("managed KB", s => s.Managed), Value("handles", s => s.Handles),
			Value("GDI", s => s.Gdi), Value("USER", s => s.User), Value("threads", s => s.Threads)
		};

		private static KeyValuePair<string, Func<Sample, double>> Value(string title, Func<Sample, double> value) => new KeyValuePair<string, Func<Sample, double>>(title, value);

		/// <summary>Writes a table to the output of the test, and all samples to a file if STETIC_MEMORY_RESULTS names a folder.</summary>
		public void Report()
		{
			string Number(double value, string format) => value.ToString(format, CultureInfo.InvariantCulture);
			var text = new StringBuilder(name + ", repeats: " + Last.Repeat + "\n");
			text.AppendLine("value".PadRight(12) + "start".PadLeft(12) + "end".PadLeft(12) + "max".PadLeft(12) + "slope".PadLeft(12) + "late slope".PadLeft(12));
			foreach(var value in values)
				text.AppendLine(value.Key.PadRight(12) + Number(value.Value(First), "0").PadLeft(12) + Number(value.Value(Last), "0").PadLeft(12) + Number(samples.Max(value.Value), "0").PadLeft(12)
					+ Number(Slope(value.Value), "0.000").PadLeft(12) + Number(LateSlope(value.Value), "0.000").PadLeft(12));
			TestContext.WriteLine(text);
			if(!(Environment.GetEnvironmentVariable("STETIC_MEMORY_RESULTS") is string folder))
				return;
			Directory.CreateDirectory(folder);
			File.AppendAllText(Path.Combine(folder, "summary.txt"), text + "\n");
			File.WriteAllLines(Path.Combine(folder, string.Join("_", name.Split(Path.GetInvalidFileNameChars())) + ".csv"), new[] { "repeat;" + string.Join(";", values.Select(v => v.Key)) }
				.Concat(samples.Select(s => s.Repeat + ";" + string.Join(";", values.Select(v => Number(v.Value(s), "0"))))));
		}

		/// <summary>The memory may grow by this many kilobytes per repeat.</summary>
		public void AssertMemory(double limit) => Assert.That(LateSlope(s => s.Private), Is.LessThan(limit), name + ": private KB per repeat");
		public void AssertManaged(double limit) => Assert.That(LateSlope(s => s.Managed), Is.LessThan(limit), name + ": managed KB per repeat");

		/// <summary>
		/// Windows, handles and threads may differ a little between two samples, but they must not grow with the repeats.
		/// A thread of the pool brings a hidden window and several handles of its own, and the pool starts and ends its threads when it likes.
		/// </summary>
		public void AssertObjects(int spread = 15)
		{
			Assert.That(Last.Gdi - First.Gdi, Is.LessThan(spread), name + ": GDI objects");
			Assert.That(Last.User - Math.Max(First.User, Last.Threads), Is.LessThan(spread), name + ": USER objects");
			Assert.That(Last.Handles - First.Handles - 6 * Math.Max(0, Last.Threads - First.Threads), Is.LessThan(spread * 6), name + ": handles");
			Assert.That(Last.Threads - First.Threads, Is.LessThan(PoolSpread), name + ": threads");
		}
	}
}
