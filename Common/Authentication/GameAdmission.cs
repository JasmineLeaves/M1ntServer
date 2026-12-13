using System.Globalization;
using System.Net;
using System.Security.Cryptography;

namespace MintServer.Authentication;

/// <summary>Transfers authenticated identity to the receive thread without writing world state.</summary>
public sealed class GameAdmission(TimeProvider? clock = null)
{
    private readonly object _gate = new();
    private readonly TimeProvider _clock = clock ?? TimeProvider.System;
    private readonly Dictionary<string, Grant> _pending = new(StringComparer.Ordinal);
    private readonly HashSet<long> _active = [];
    private sealed record Grant(long AccountId, IPAddress Remote, DateTimeOffset Expires);

    public string Issue(long accountId, IPAddress remote)
    {
        if (accountId <= 0) throw new ArgumentOutOfRangeException(nameof(accountId));
        lock (_gate)
        {
            foreach (var key in _pending.Where(pair => pair.Value.Expires <= _clock.GetUtcNow()).Select(pair => pair.Key).ToArray())
            {
                _pending.Remove(key);
            }
            if (_pending.Count >= 10000) throw new InvalidOperationException("Too many pending game admissions.");
            // Preserve the reference's 9_<numeric> UID shape; use an unpredictable, single-use value.
            string unique;
            do
            {
                var random = BitConverter.ToUInt64(RandomNumberGenerator.GetBytes(8)) & 0x7FFFFFFFFFFFFFFFUL;
                unique = "9_" + random.ToString(CultureInfo.InvariantCulture);
            }
            while (_pending.ContainsKey(unique));
            _pending.Add(unique, new(accountId, remote, _clock.GetUtcNow().AddMinutes(5)));
            return unique;
        }
    }

    public bool TryEnter(string unique, IPAddress remote, out long accountId)
    {
        accountId = 0;
        lock (_gate)
        {
            if (!_pending.TryGetValue(unique, out var grant) || grant.Expires <= _clock.GetUtcNow()
                || !grant.Remote.Equals(remote) || _active.Contains(grant.AccountId)) return false;
            _pending.Remove(unique);
            _active.Add(grant.AccountId);
            accountId = grant.AccountId;
            return true;
        }
    }

    public bool TryEnter(string unique, string? requestUrl, IPAddress remote, out long accountId, out string issuedUnique, out string matchMode)
    {
        accountId = 0;
        issuedUnique = string.Empty;
        matchMode = "none";
        lock (_gate)
        {
            var now = _clock.GetUtcNow();
            if (!string.IsNullOrEmpty(unique) && _pending.TryGetValue(unique, out var exact)
                && exact.Expires > now && exact.Remote.Equals(remote) && !_active.Contains(exact.AccountId))
            {
                _pending.Remove(unique);
                _active.Add(exact.AccountId);
                accountId = exact.AccountId;
                issuedUnique = unique;
                matchMode = "exact";
                return true;
            }

            List<KeyValuePair<string, Grant>>? peerCandidates = null;
            foreach (var pair in _pending)
            {
                if (pair.Value.Expires <= now || !pair.Value.Remote.Equals(remote) || _active.Contains(pair.Value.AccountId))
                    continue;
                if (!string.IsNullOrEmpty(requestUrl) && requestUrl.Contains(pair.Key, StringComparison.Ordinal))
                {
                    _pending.Remove(pair.Key);
                    _active.Add(pair.Value.AccountId);
                    accountId = pair.Value.AccountId;
                    issuedUnique = pair.Key;
                    matchMode = "url";
                    return true;
                }
                peerCandidates ??= [];
                peerCandidates.Add(pair);
            }

            if (peerCandidates is { Count: 1 })
            {
                var single = peerCandidates[0];
                _pending.Remove(single.Key);
                _active.Add(single.Value.AccountId);
                accountId = single.Value.AccountId;
                issuedUnique = single.Key;
                matchMode = "peer";
                return true;
            }

            return false;
        }
    }

    public void Leave(long accountId)
    {
        lock (_gate) { _active.Remove(accountId); }
    }
}
