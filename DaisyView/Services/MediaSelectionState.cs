using System.Collections.Generic;
using System.Linq;
using DaisyView.Models;

namespace DaisyView.Services;

/// <summary>
/// Applies marked and active-image selection rules independent of WPF.
/// </summary>
public static class MediaSelectionState
{
    public static void ToggleMarked(ImageFile? image)
    {
        if (image != null)
            image.IsMarked = !image.IsMarked;
    }

    public static void SelectAll(IEnumerable<ImageFile> images)
    {
        foreach (var image in images)
            image.IsMarked = true;
    }

    public static void InvertSelection(IEnumerable<ImageFile> images)
    {
        foreach (var image in images)
            image.IsMarked = !image.IsMarked;
    }

    public static ImageFile? SetActive(
        IEnumerable<ImageFile> images,
        ImageFile? requestedImage)
    {
        var imageList = images.ToList();
        foreach (var image in imageList)
            image.IsActive = false;

        if (requestedImage == null)
            return null;

        requestedImage.IsActive = true;
        return requestedImage;
    }

    public static ImageFile? SetActiveOrFirst(IEnumerable<ImageFile> images)
    {
        var imageList = images.ToList();
        if (imageList.Count == 0)
        {
            foreach (var image in imageList)
                image.IsActive = false;
            return null;
        }

        return SetActive(imageList, imageList[0]);
    }
}
