using System;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;

namespace GtkSharpSteticDesigner.Core
{
	/// <summary>A text file that can be written back with the same encoding. Old files may be in the encoding of the system.</summary>
	public sealed class SourceFile
	{
		private static readonly Encoding[] marked = { new UTF8Encoding(true, true), new UnicodeEncoding(false, true, true), new UnicodeEncoding(true, true, true) };
		private readonly Encoding encoding;
		private readonly byte[] mark;

		public SourceFile(byte[] bytes)
		{
			Bytes = bytes;
			encoding = marked.FirstOrDefault(e => bytes.Take(e.GetPreamble().Length).SequenceEqual(e.GetPreamble()));
			mark = encoding?.GetPreamble() ?? new byte[0];
			if(encoding == null) {
				encoding = new UTF8Encoding(false, true);
				try {
					Text = encoding.GetString(bytes);
					return;
				} catch(DecoderFallbackException) {
					encoding = Encoding.GetEncoding(Encoding.Default.CodePage, EncoderFallback.ExceptionFallback, DecoderFallback.ReplacementFallback);
				}
			}
			Text = encoding.GetString(bytes, mark.Length, bytes.Length - mark.Length);
		}

		public static SourceFile Read(string path) => new SourceFile(File.ReadAllBytes(path));

		public byte[] Bytes { get; }
		public string Text { get; }

		/// <summary>Tells two versions of the file apart.</summary>
		public string Stamp
		{
			get {
				using(var hash = SHA1.Create())
					return Convert.ToBase64String(hash.ComputeHash(Bytes));
			}
		}

		/// <summary>The bytes of another text in the encoding of this file.</summary>
		public byte[] With(string text)
		{
			try {
				if(!mark.Concat(encoding.GetBytes(Text)).SequenceEqual(Bytes))
					throw new InvalidDataException("The encoding of the file is not known");
				return mark.Concat(encoding.GetBytes(text)).ToArray();
			} catch(EncoderFallbackException) {
				throw new InvalidDataException("The new name cannot be written in the encoding of the file");
			}
		}
	}
}
