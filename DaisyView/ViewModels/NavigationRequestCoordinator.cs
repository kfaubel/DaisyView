using System;
using System.Threading;

namespace DaisyView.ViewModels;

/// <summary>
/// Tracks the active asynchronous navigation request and invalidates superseded requests.
/// </summary>
public sealed class NavigationRequestCoordinator : IDisposable
{
    private readonly object _syncRoot = new();
    private CancellationTokenSource? _currentCancellation;
    private long _currentId;
    private bool _disposed;

    /// <summary>
    /// Cancels the active request and creates a new navigation request.
    /// </summary>
    public NavigationRequest BeginRequest()
    {
        lock (_syncRoot)
        {
            if (_disposed)
                throw new ObjectDisposedException(nameof(NavigationRequestCoordinator));

            _currentCancellation?.Cancel();
            _currentCancellation?.Dispose();

            _currentCancellation = new CancellationTokenSource();
            _currentId++;

            return new NavigationRequest(_currentId, _currentCancellation);
        }
    }

    /// <summary>
    /// Returns whether a navigation request is still the active request.
    /// </summary>
    public bool IsCurrent(NavigationRequest request)
    {
        if (request == null)
            return false;

        lock (_syncRoot)
        {
            return !_disposed
                && request.Id == _currentId
                && !request.CancellationToken.IsCancellationRequested;
        }
    }

    /// <summary>
    /// Cancels the active navigation request.
    /// </summary>
    public void CancelCurrent()
    {
        lock (_syncRoot)
        {
            if (_disposed)
                return;

            _currentCancellation?.Cancel();
            _currentId++;
        }
    }

    public void Dispose()
    {
        lock (_syncRoot)
        {
            if (_disposed)
                return;

            _disposed = true;
            _currentCancellation?.Cancel();
            _currentCancellation?.Dispose();
            _currentCancellation = null;
            _currentId++;
        }
    }
}

/// <summary>
/// Represents one navigation operation and its cancellation scope.
/// </summary>
public sealed class NavigationRequest
{
    internal NavigationRequest(long id, CancellationTokenSource cancellation)
    {
        Id = id;
        CancellationToken = cancellation.Token;
        Cancellation = cancellation;
    }

    internal long Id { get; }
    internal CancellationTokenSource Cancellation { get; }

    /// <summary>
    /// Token used by asynchronous file-system work for this navigation.
    /// </summary>
    public CancellationToken CancellationToken { get; }
}
