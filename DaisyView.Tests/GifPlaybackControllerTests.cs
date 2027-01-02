using System;
using System.IO;
using System.Threading;
using System.Windows;
using DaisyView.Helpers;
using Xunit;

namespace DaisyView.Tests;

public class GifPlaybackControllerTests
{
    [Theory]
    [InlineData(0, 100)]
    [InlineData(1, 100)]
    [InlineData(2, 20)]
    [InlineData(10, 100)]
    [InlineData(100, 1000)]
    public void NormalizeDelay_FollowsStandardGifRules(int delayCentiseconds, int expectedMs)
    {
        Assert.Equal(TimeSpan.FromMilliseconds(expectedMs), GifPlaybackController.NormalizeDelay(delayCentiseconds));
    }

    [Fact]
    public void SingleFrameGif_ReportsNotAnimated()
    {
        RunOnStaThread(() =>
        {
            using var stream = BuildTestGif(
                width: 2,
                height: 2,
                frames: new[]
                {
                    new TestGifFrame(Left: 0, Top: 0, Width: 2, Height: 2, ColorIndex: 1, DelayCs: 100, Disposal: 0)
                });

            using var controller = GifPlaybackController.LoadFromStream(stream);

            Assert.Equal(1, controller.FrameCount);
            Assert.False(controller.IsAnimated);
            Assert.Equal(0.0, controller.ProgressRatio);
        });
    }

    [Fact]
    public void MultiFrameGif_AdvancesLoopsAndSeeksMultipleTimes()
    {
        RunOnStaThread(() =>
        {
            // 40 frames x 1 second each = 40 seconds total
            var frames = new TestGifFrame[40];
            for (int i = 0; i < frames.Length; i++)
            {
                frames[i] = new TestGifFrame(
                    Left: 0,
                    Top: 0,
                    Width: 2,
                    Height: 2,
                    ColorIndex: (byte)(i % 3 + 1),
                    DelayCs: 100, // 1.0s
                    Disposal: 1);
            }

            using var stream = BuildTestGif(width: 2, height: 2, frames);
            using var controller = GifPlaybackController.LoadFromStream(stream);

            Assert.Equal(40, controller.FrameCount);
            Assert.True(controller.IsAnimated);
            Assert.Equal(TimeSpan.FromSeconds(40), controller.TotalDuration);
            Assert.Equal(0, controller.CurrentFrameIndex);

            // Tap 's' three times -> 10s, 20s, 30s
            controller.SeekBy(TimeSpan.FromSeconds(10));
            Assert.Equal(10, controller.CurrentFrameIndex);

            controller.SeekBy(TimeSpan.FromSeconds(10));
            Assert.Equal(20, controller.CurrentFrameIndex);

            controller.SeekBy(TimeSpan.FromSeconds(10));
            Assert.Equal(30, controller.CurrentFrameIndex);

            // Tap 'b' twice -> 20s, 10s (exercises snapshot-backed backward seek across frame 25)
            controller.SeekBy(TimeSpan.FromSeconds(-10));
            Assert.Equal(20, controller.CurrentFrameIndex);

            controller.SeekBy(TimeSpan.FromSeconds(-10));
            Assert.Equal(10, controller.CurrentFrameIndex);

            // Tap 'b' twice more -> 0s, clamped at 0s
            controller.SeekBy(TimeSpan.FromSeconds(-10));
            Assert.Equal(0, controller.CurrentFrameIndex);

            controller.SeekBy(TimeSpan.FromSeconds(-10));
            Assert.Equal(0, controller.CurrentFrameIndex);

            // Seek past end clamps to last frame (index 39), then AdvanceFrame wraps to 0
            controller.SeekBy(TimeSpan.FromSeconds(60));
            Assert.Equal(39, controller.CurrentFrameIndex);
            Assert.Equal(1.0, controller.ProgressRatio, precision: 6);

            controller.AdvanceFrame();
            Assert.Equal(0, controller.CurrentFrameIndex);
        });
    }

    [Fact]
    public void MultiFrameGif_AppliesDisposalMethodsCorrectly()
    {
        RunOnStaThread(() =>
        {
            // Palette: 0 = transparent, 1 = Red (255,0,0), 2 = Green (0,255,0), 3 = Blue (0,0,255)
            // Frame 0: Full 2x2 Red, DoNotDispose (1)
            // Frame 1: Top-left 1x1 Green, RestoreBackground (2) -> after frame 1, (0,0) cleared to transparent
            // Frame 2: Bottom-right 1x1 Blue, RestorePrevious (3) -> before frame 2 canvas is saved, after frame 2 restored
            // Frame 3: Top-right 1x1 Green, DoNotDispose (1) -> (1,1) should be restored back to Red!
            var frames = new[]
            {
                new TestGifFrame(Left: 0, Top: 0, Width: 2, Height: 2, ColorIndex: 1, DelayCs: 10, Disposal: 1),
                new TestGifFrame(Left: 0, Top: 0, Width: 1, Height: 1, ColorIndex: 2, DelayCs: 10, Disposal: 2),
                new TestGifFrame(Left: 1, Top: 1, Width: 1, Height: 1, ColorIndex: 3, DelayCs: 10, Disposal: 3),
                new TestGifFrame(Left: 1, Top: 0, Width: 1, Height: 1, ColorIndex: 2, DelayCs: 10, Disposal: 1),
            };

            using var stream = BuildTestGif(width: 2, height: 2, frames);
            using var controller = GifPlaybackController.LoadFromStream(stream);

            // Frame 0: (0,0) Red, (1,1) Red
            AssertPixel(controller, 0, 0, r: 255, g: 0, b: 0, a: 255);
            AssertPixel(controller, 1, 1, r: 255, g: 0, b: 0, a: 255);

            // Frame 1: (0,0) Green, (1,1) still Red
            controller.AdvanceFrame();
            AssertPixel(controller, 0, 0, r: 0, g: 255, b: 0, a: 255);
            AssertPixel(controller, 1, 1, r: 255, g: 0, b: 0, a: 255);

            // Frame 2: Frame 1 had RestoreBackground -> (0,0) cleared to transparent; (1,1) now Blue
            controller.AdvanceFrame();
            AssertPixel(controller, 0, 0, r: 0, g: 0, b: 0, a: 0);
            AssertPixel(controller, 1, 1, r: 0, g: 0, b: 255, a: 255);

            // Frame 3: Frame 2 had RestorePrevious -> (1,1) restored back to Red; (1,0) now Green
            controller.AdvanceFrame();
            AssertPixel(controller, 0, 0, r: 0, g: 0, b: 0, a: 0);
            AssertPixel(controller, 1, 0, r: 0, g: 255, b: 0, a: 255);
            AssertPixel(controller, 1, 1, r: 255, g: 0, b: 0, a: 255);
        });
    }

    private static void AssertPixel(GifPlaybackController controller, int x, int y, byte r, byte g, byte b, byte a)
    {
        var pixels = new byte[4];
        controller.Bitmap.CopyPixels(new Int32Rect(x, y, 1, 1), pixels, 4, 0);
        Assert.Equal(b, pixels[0]);
        Assert.Equal(g, pixels[1]);
        Assert.Equal(r, pixels[2]);
        Assert.Equal(a, pixels[3]);
    }

    private static void RunOnStaThread(Action action)
    {
        Exception? captured = null;
        var thread = new Thread(() =>
        {
            try
            {
                action();
            }
            catch (Exception ex)
            {
                captured = ex;
            }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();

        if (captured != null)
            throw captured;
    }

    private readonly record struct TestGifFrame(
        ushort Left,
        ushort Top,
        ushort Width,
        ushort Height,
        byte ColorIndex,
        ushort DelayCs,
        byte Disposal);

    /// <summary>
    /// Encodes a minimal valid GIF89a with a 4-color global palette (0=transparent, 1=Red, 2=Green, 3=Blue)
    /// and uncompressed LZW image data (each pixel emitted with Clear/EOI codes for 2-bit min code size).
    /// </summary>
    private static MemoryStream BuildTestGif(ushort width, ushort height, TestGifFrame[] frames)
    {
        var ms = new MemoryStream();
        using var bw = new BinaryWriter(ms, System.Text.Encoding.ASCII, leaveOpen: true);

        // Header
        bw.Write("GIF89a".ToCharArray());

        // Logical Screen Descriptor (4-color global table: GCT flag=1, color res=1, sort=0, size=1 => 0x91)
        bw.Write(width);
        bw.Write(height);
        bw.Write((byte)0x91);
        bw.Write((byte)0); // background index
        bw.Write((byte)0); // pixel aspect ratio

        // Global Color Table (4 entries * 3 bytes)
        bw.Write(new byte[]
        {
            0, 0, 0,       // 0: black (transparent index)
            255, 0, 0,     // 1: red
            0, 255, 0,     // 2: green
            0, 0, 255      // 3: blue
        });

        // Netscape 2.0 infinite loop application extension
        bw.Write((byte)0x21);
        bw.Write((byte)0xFF);
        bw.Write((byte)11);
        bw.Write("NETSCAPE2.0".ToCharArray());
        bw.Write((byte)3);
        bw.Write((byte)1);
        bw.Write((ushort)0);
        bw.Write((byte)0);

        foreach (var f in frames)
        {
            // Graphic Control Extension
            bw.Write((byte)0x21);
            bw.Write((byte)0xF9);
            bw.Write((byte)4);
            byte packedGce = (byte)(((f.Disposal & 0x07) << 2) | 0x01); // transparent color flag = 1
            bw.Write(packedGce);
            bw.Write(f.DelayCs);
            bw.Write((byte)0); // transparent color index = 0
            bw.Write((byte)0);

            // Image Descriptor
            bw.Write((byte)0x2C);
            bw.Write(f.Left);
            bw.Write(f.Top);
            bw.Write(f.Width);
            bw.Write(f.Height);
            bw.Write((byte)0x00); // no local color table, non-interlaced

            // Image Data (LZW minimum code size = 2 => Clear=4, EOI=5, codes are 3 bits each if we emit Clear between pixels)
            bw.Write((byte)2);
            var lzwBytes = EncodeSolidColorLzw2Bit(f.Width * f.Height, f.ColorIndex);
            bw.Write((byte)lzwBytes.Length);
            bw.Write(lzwBytes);
            bw.Write((byte)0); // block terminator
        }

        // Trailer
        bw.Write((byte)0x3B);
        ms.Position = 0;
        return ms;
    }

    private static byte[] EncodeSolidColorLzw2Bit(int pixelCount, byte colorIndex)
    {
        // Emit Clear(4) before every pixel so the LZW table never grows past 3-bit codes!
        var output = new MemoryStream();
        int bitBuffer = 0;
        int bitCount = 0;

        void WriteCode(int code)
        {
            bitBuffer |= (code << bitCount);
            bitCount += 3;
            while (bitCount >= 8)
            {
                output.WriteByte((byte)(bitBuffer & 0xFF));
                bitBuffer >>= 8;
                bitCount -= 8;
            }
        }

        WriteCode(4); // Clear
        for (int i = 0; i < pixelCount; i++)
        {
            WriteCode(colorIndex & 0x03);
            WriteCode(4); // Clear to keep code width at 3 bits
        }
        WriteCode(5); // EOI

        if (bitCount > 0)
        {
            output.WriteByte((byte)(bitBuffer & 0xFF));
        }

        return output.ToArray();
    }
}
