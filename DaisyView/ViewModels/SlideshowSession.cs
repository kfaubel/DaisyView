using System;
using System.Collections.Generic;
using DaisyView.Models;

namespace DaisyView.ViewModels;

/// <summary>
/// Stores slideshow order, active index, mark state, and audio state.
/// </summary>
public sealed class SlideshowSession
{
    public SlideshowSession(
        IReadOnlyList<ImageFile> images,
        int activeImageIndex,
        bool audioEnabled)
    {
        Images = new List<ImageFile>(images);
        CurrentIndex = Images.Count == 0
            ? -1
            : Math.Clamp(activeImageIndex, 0, Images.Count - 1);
        AudioEnabled = audioEnabled;
    }

    public List<ImageFile> Images { get; }
    public int CurrentIndex { get; private set; }
    public bool AudioEnabled { get; private set; }

    public ImageFile? CurrentImage =>
        CurrentIndex >= 0 && CurrentIndex < Images.Count
            ? Images[CurrentIndex]
            : null;

    public void SetIndex(int index)
    {
        if (Images.Count == 0)
        {
            CurrentIndex = -1;
            return;
        }

        CurrentIndex = Math.Clamp(index, 0, Images.Count - 1);
    }

    public void Next()
    {
        if (Images.Count == 0)
            return;

        CurrentIndex = (CurrentIndex + 1) % Images.Count;
    }

    public void Previous()
    {
        if (Images.Count == 0)
            return;

        CurrentIndex = (CurrentIndex - 1 + Images.Count) % Images.Count;
    }

    public void MarkCurrent()
    {
        if (CurrentImage != null)
            CurrentImage.IsMarked = !CurrentImage.IsMarked;
    }

    public void ToggleAudio()
    {
        AudioEnabled = !AudioEnabled;
    }

    public void SetAudioEnabled(bool enabled)
    {
        AudioEnabled = enabled;
    }
}
