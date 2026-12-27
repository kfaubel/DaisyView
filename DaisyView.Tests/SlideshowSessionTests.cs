using System.Collections.Generic;
using DaisyView.Models;
using DaisyView.ViewModels;
using Xunit;

namespace DaisyView.Tests;

public class SlideshowSessionTests
{
    [Fact]
    public void Next_WrapsFromLastToFirst()
    {
        var session = CreateSession();
        session.SetIndex(1);

        session.Next();

        Assert.Equal(0, session.CurrentIndex);
    }

    [Fact]
    public void Previous_WrapsFromFirstToLast()
    {
        var session = CreateSession();

        session.Previous();

        Assert.Equal(1, session.CurrentIndex);
    }

    [Fact]
    public void MarkCurrent_TogglesMarkState()
    {
        var session = CreateSession();

        session.MarkCurrent();

        Assert.True(session.CurrentImage!.IsMarked);
        session.MarkCurrent();
        Assert.False(session.CurrentImage!.IsMarked);
    }

    [Fact]
    public void ToggleAudio_ChangesAudioState()
    {
        var session = CreateSession();

        Assert.True(session.AudioEnabled);
        session.ToggleAudio();
        Assert.False(session.AudioEnabled);
    }

    [Fact]
    public void SetAudioEnabled_UpdatesAudioStateExplicitly()
    {
        var session = CreateSession();

        session.SetAudioEnabled(false);
        Assert.False(session.AudioEnabled);

        session.SetAudioEnabled(false);
        Assert.False(session.AudioEnabled);

        session.SetAudioEnabled(true);
        Assert.True(session.AudioEnabled);
    }

    [Fact]
    public void GetImages_ReturnsSessionList()
    {
        var session = CreateSession();

        Assert.Equal(2, session.Images.Count);
    }

    private static SlideshowSession CreateSession()
    {
        var images = new List<ImageFile>
        {
            new ImageFile { FileName = "one.jpg", FilePath = "C:\\One\\one.jpg" },
            new ImageFile { FileName = "two.jpg", FilePath = "C:\\Two\\two.jpg" }
        };
        return new SlideshowSession(images, 0, true);
    }
}
