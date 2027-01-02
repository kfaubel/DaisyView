using System;
using DaisyView.Services;
using Xunit;

namespace DaisyView.Tests;

public class WebView2MediaHelperTests
{
    [Fact]
    public void BuildMediaUrl_EncodesSpecialCharactersAndCacheBust()
    {
        var url = WebView2MediaHelper.BuildMediaUrl(@"C:\Videos\my clip #1 (50%).webm", "42");

        Assert.StartsWith($"https://{WebView2MediaHelper.VirtualHostName}/", url);
        Assert.Contains("my%20clip%20%231%20%2850%25%29.webm", url);
        Assert.EndsWith("?v=42", url);
    }

    [Fact]
    public void BuildMediaUrl_WithoutCacheBust_HasNoQueryString()
    {
        var url = WebView2MediaHelper.BuildMediaUrl(@"C:\Videos\sample.webm");

        Assert.Equal($"https://{WebView2MediaHelper.VirtualHostName}/sample.webm", url);
    }

    [Fact]
    public void BuildHostUrl_UsesHostVirtualHostName()
    {
        var url = WebView2MediaHelper.BuildHostUrl("player.html");

        Assert.Equal($"https://{WebView2MediaHelper.HostVirtualHostName}/player.html", url);
    }

    [Fact]
    public void TryDecodeDataUrlBytes_DecodesValidBase64DataUrl()
    {
        var expected = new byte[] { 0xFF, 0xD8, 0xFF, 0xE0, 0x00, 0x10 };
        var dataUrl = "data:image/jpeg;base64," + Convert.ToBase64String(expected);

        var decoded = WebView2MediaHelper.TryDecodeDataUrlBytes(dataUrl);

        Assert.Equal(expected, decoded);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("not-a-data-url")]
    [InlineData("data:image/jpeg;base64,")]
    [InlineData("data:image/jpeg;base64,!!!invalid!!!")]
    public void TryDecodeDataUrlBytes_ReturnsNull_ForInvalidInput(string? dataUrl)
    {
        Assert.Null(WebView2MediaHelper.TryDecodeDataUrlBytes(dataUrl));
    }

    [Fact]
    public void BuildPlayerHtml_IncludesControlsAndMessageHooks()
    {
        var html = WebView2MediaHelper.BuildPlayerHtml();

        Assert.Contains("window.daisyPlayer", html);
        Assert.Contains("window.chrome.webview.postMessage", html);
        Assert.Contains("autoplay loop playsinline", html);
        Assert.Contains("setCursorHidden", html);
        Assert.Contains("setPaused", html);
        Assert.Contains("seekBy", html);
        Assert.Contains("pendingSeekTarget", html);
        Assert.Contains("type: 'progress'", html);
        Assert.Contains("requestAnimationFrame", html);
    }

    [Fact]
    public void BuildThumbnailHtml_IncludesCaptureFunctionAndPostMessage()
    {
        var html = WebView2MediaHelper.BuildThumbnailHtml();

        Assert.Contains("window.captureWebMFrame", html);
        Assert.Contains("captureResult", html);
        Assert.Contains("window.chrome.webview.postMessage", html);
        Assert.Contains("toDataURL('image/jpeg'", html);
    }

    [Theory]
    [InlineData("bytes=0-99", 1000, 0, 99)]
    [InlineData("bytes=500-", 1000, 500, 999)]
    [InlineData("bytes=-200", 1000, 800, 999)]
    [InlineData("bytes=900-5000", 1000, 900, 999)]
    [InlineData("bytes=0-0", 1000, 0, 0)]
    public void TryParseByteRange_ParsesValidRanges(string header, long total, long expectedStart, long expectedEnd)
    {
        var ok = WebView2MediaHelper.TryParseByteRange(header, total, out var range);

        Assert.True(ok);
        Assert.Equal(expectedStart, range.Start);
        Assert.Equal(expectedEnd, range.End);
        Assert.Equal((expectedEnd - expectedStart) + 1, range.Length);
    }

    [Theory]
    [InlineData(null, 1000)]
    [InlineData("", 1000)]
    [InlineData("items=0-10", 1000)]
    [InlineData("bytes=-", 1000)]
    [InlineData("bytes=1000-1001", 1000)]
    [InlineData("bytes=50-10", 1000)]
    [InlineData("bytes=0-10", 0)]
    public void TryParseByteRange_ReturnsFalse_ForInvalidRanges(string? header, long total)
    {
        Assert.False(WebView2MediaHelper.TryParseByteRange(header, total, out _));
    }
}
