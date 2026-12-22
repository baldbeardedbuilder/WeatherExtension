// Copyright (c) Bald Bearded Builder LLC
// Bald Bearded Builder LLC licenses this file to you under the MIT license.
// See the LICENSE file in the project root for more information.

using System.Buffers.Binary;
using System.IO;
using System.IO.Compression;

namespace Microsoft.CmdPal.Ext.Weather.Services;

/// <summary>
/// A tiny anti-aliased RGBA canvas that encodes to PNG. Adaptive Cards can't
/// draw arcs or range bars, so the dock flyout renders them as images. This
/// avoids System.Drawing, which isn't trim or AOT safe.
/// </summary>
internal sealed class PngCanvas
{
	private readonly float[] _pixels;

	public PngCanvas(int width, int height)
	{
		ArgumentOutOfRangeException.ThrowIfNegativeOrZero(width);
		ArgumentOutOfRangeException.ThrowIfNegativeOrZero(height);

		Width = width;
		Height = height;
		_pixels = new float[width * height * 4];
	}

	public int Width { get; }

	public int Height { get; }

	public void FillRoundedRect(float x, float y, float width, float height, float radius, PngColor color)
	{
		var cx = x + (width / 2);
		var cy = y + (height / 2);
		var hx = (width / 2) - radius;
		var hy = (height / 2) - radius;

		Fill(x - 1, y - 1, x + width + 1, y + height + 1, color, (px, py) =>
		{
			var qx = MathF.Max(MathF.Abs(px - cx) - hx, 0);
			var qy = MathF.Max(MathF.Abs(py - cy) - hy, 0);
			return MathF.Sqrt((qx * qx) + (qy * qy)) - radius;
		});
	}

	public void FillCircle(float cx, float cy, float radius, PngColor color)
	{
		Fill(cx - radius - 1, cy - radius - 1, cx + radius + 1, cy + radius + 1, color, (px, py) =>
			MathF.Sqrt(((px - cx) * (px - cx)) + ((py - cy) * (py - cy))) - radius);
	}

	public void StrokeLine(float x1, float y1, float x2, float y2, float thickness, PngColor color)
	{
		var half = thickness / 2;
		Fill(MathF.Min(x1, x2) - half - 1, MathF.Min(y1, y2) - half - 1, MathF.Max(x1, x2) + half + 1, MathF.Max(y1, y2) + half + 1, color, (px, py) =>
		{
			var dx = x2 - x1;
			var dy = y2 - y1;
			var lengthSquared = (dx * dx) + (dy * dy);
			var t = lengthSquared == 0 ? 0 : Math.Clamp((((px - x1) * dx) + ((py - y1) * dy)) / lengthSquared, 0, 1);
			var ex = px - (x1 + (t * dx));
			var ey = py - (y1 + (t * dy));
			return MathF.Sqrt((ex * ex) + (ey * ey)) - half;
		});
	}

	/// <summary>
	/// Strokes the upper half of a circle, starting at the left (west) end and
	/// sweeping clockwise toward the right by <paramref name="fraction"/> (0 to 1).
	/// A non-zero <paramref name="dashLength"/> draws a dashed line.
	/// </summary>
	public void StrokeUpperArc(float cx, float cy, float radius, float fraction, float thickness, PngColor color, float dashLength = 0, float gapLength = 0)
	{
		fraction = Math.Clamp(fraction, 0, 1);
		if (fraction <= 0)
		{
			return;
		}

		var half = thickness / 2;
		var sweep = MathF.PI * fraction;
		var period = dashLength + gapLength;

		Fill(cx - radius - half - 1, cy - radius - half - 1, cx + radius + half + 1, cy + half + 1, color, (px, py) =>
		{
			var dx = px - cx;
			var dy = cy - py;
			var travelled = MathF.PI - MathF.Atan2(dy, dx);
			if (dy < 0 || travelled > sweep)
			{
				return float.MaxValue;
			}

			if (dashLength > 0 && ((travelled * radius) % period) > dashLength)
			{
				return float.MaxValue;
			}

			return MathF.Abs(MathF.Sqrt((dx * dx) + (dy * dy)) - radius) - half;
		});

		if (dashLength <= 0)
		{
			FillCircle(cx - radius, cy, half, color);
			var endAngle = MathF.PI - sweep;
			FillCircle(cx + (radius * MathF.Cos(endAngle)), cy - (radius * MathF.Sin(endAngle)), half, color);
		}
	}

	public byte[] EncodePng()
	{
		var stride = (Width * 4) + 1;
		var raw = new byte[stride * Height];
		for (var y = 0; y < Height; y++)
		{
			var row = y * stride;
			raw[row] = 0;
			for (var x = 0; x < Width; x++)
			{
				var source = ((y * Width) + x) * 4;
				var alpha = _pixels[source + 3];
				var target = row + 1 + (x * 4);
				for (var channel = 0; channel < 3; channel++)
				{
					var value = alpha > 0 ? _pixels[source + channel] / alpha : 0;
					raw[target + channel] = ToByte(value);
				}

				raw[target + 3] = ToByte(alpha);
			}
		}

		using var compressed = new MemoryStream();
		using (var zlib = new ZLibStream(compressed, CompressionLevel.Optimal, leaveOpen: true))
		{
			zlib.Write(raw);
		}

		using var png = new MemoryStream();
		png.Write([0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A]);

		var header = new byte[13];
		BinaryPrimitives.WriteInt32BigEndian(header.AsSpan(0), Width);
		BinaryPrimitives.WriteInt32BigEndian(header.AsSpan(4), Height);
		header[8] = 8;
		header[9] = 6;
		WriteChunk(png, "IHDR"u8, header);
		WriteChunk(png, "IDAT"u8, compressed.ToArray());
		WriteChunk(png, "IEND"u8, []);
		return png.ToArray();
	}

	public string ToDataUri() => $"data:image/png;base64,{Convert.ToBase64String(EncodePng())}";

	private void Fill(float left, float top, float right, float bottom, PngColor color, Func<float, float, float> signedDistance)
	{
		var x0 = Math.Max(0, (int)MathF.Floor(left));
		var y0 = Math.Max(0, (int)MathF.Floor(top));
		var x1 = Math.Min(Width - 1, (int)MathF.Ceiling(right));
		var y1 = Math.Min(Height - 1, (int)MathF.Ceiling(bottom));

		for (var y = y0; y <= y1; y++)
		{
			for (var x = x0; x <= x1; x++)
			{
				var distance = signedDistance(x + 0.5f, y + 0.5f);
				var coverage = Math.Clamp(0.5f - distance, 0, 1);
				if (coverage > 0)
				{
					Blend(x, y, color, coverage);
				}
			}
		}
	}

	private void Blend(int x, int y, PngColor color, float coverage)
	{
		var index = ((y * Width) + x) * 4;
		var alpha = color.A * coverage;
		var keep = 1 - alpha;
		_pixels[index] = (color.R * alpha) + (_pixels[index] * keep);
		_pixels[index + 1] = (color.G * alpha) + (_pixels[index + 1] * keep);
		_pixels[index + 2] = (color.B * alpha) + (_pixels[index + 2] * keep);
		_pixels[index + 3] = alpha + (_pixels[index + 3] * keep);
	}

	private static byte ToByte(float value) => (byte)Math.Clamp(MathF.Round(value * 255), 0, 255);

	private static void WriteChunk(Stream stream, ReadOnlySpan<byte> type, byte[] data)
	{
		Span<byte> length = stackalloc byte[4];
		BinaryPrimitives.WriteInt32BigEndian(length, data.Length);
		stream.Write(length);
		stream.Write(type);
		stream.Write(data);

		var crc = Crc32.Update(Crc32.Update(0xFFFFFFFFu, type), data) ^ 0xFFFFFFFFu;
		Span<byte> crcBytes = stackalloc byte[4];
		BinaryPrimitives.WriteUInt32BigEndian(crcBytes, crc);
		stream.Write(crcBytes);
	}

	private static class Crc32
	{
		private static readonly uint[] Table = BuildTable();

		public static uint Update(uint crc, ReadOnlySpan<byte> data)
		{
			foreach (var b in data)
			{
				crc = Table[(crc ^ b) & 0xFF] ^ (crc >> 8);
			}

			return crc;
		}

		private static uint[] BuildTable()
		{
			var table = new uint[256];
			for (uint n = 0; n < 256; n++)
			{
				var c = n;
				for (var k = 0; k < 8; k++)
				{
					c = (c & 1) != 0 ? 0xEDB88320u ^ (c >> 1) : c >> 1;
				}

				table[n] = c;
			}

			return table;
		}
	}
}

internal readonly record struct PngColor(float R, float G, float B, float A)
{
	public static PngColor FromRgb(byte r, byte g, byte b, float alpha = 1) => new(r / 255f, g / 255f, b / 255f, alpha);
}
