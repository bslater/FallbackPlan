using FallbackPlan.Domain;
using FallbackPlan.Domain.Identifiers;
using FallbackPlan.Repository.Format.Manifests;

namespace FallbackPlan.Restore;

/// <summary>
/// The names each folder's tree gives the accounts and groups its access
/// lists name by number, read for a restore that translates a Linux ACL or
/// a Windows security descriptor (ADR-0234 §3 and §4): a folder's whole
/// chain, head and continuations, read once however many of its entries
/// need it, and its names merged.
/// </summary>
/// <remarks>
/// <para>
/// An entry's names are in the manifest of its folder's chain that holds it,
/// and a folder's own in its head. A reader may take a number's name from any
/// manifest of the chain (specification 06 §5.1), so one merge serves the
/// folder's own access lists and every entry's alike.
/// </para>
/// <para>
/// A chain that will not read to its end, runs back on itself, or gives one
/// account two names is damage (specification 06 §9). Its names are not
/// used, and every access list they would translate is held back, saying
/// why. A read the restore was stopped in is not kept, so nothing is
/// remembered of it.
/// </para>
/// </remarks>
/// <param name="read">Reads one tree manifest's record, or answers null where it will not read.</param>
internal sealed class RestoreAccountNames(Func<ObjectId, CancellationToken, ValueTask<byte[]?>> read)
{
    /// <summary>Why a chain's names are not used where a manifest of it will not read.</summary>
    private const string TreeUnread = "its tree would not read";

    private readonly Dictionary<ObjectId, FolderAccountNames> _folders = [];

    /// <summary>The names the folder whose chain starts at <paramref name="head"/> gives, read the first time it is asked.</summary>
    /// <param name="head">The folder's head tree.</param>
    /// <param name="cancellationToken">Stops the read; the folder's names are then not used for this entry.</param>
    public async ValueTask<FolderAccountNames> OfAsync(ObjectId head, CancellationToken cancellationToken)
    {
        if (_folders.TryGetValue(head, out var known))
        {
            return known;
        }

        try
        {
            known = await ReadAsync(head, cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            return FolderAccountNames.Unread("the restore was stopped before its tree was read");
        }

        _folders[head] = known;
        return known;
    }

    private async ValueTask<FolderAccountNames> ReadAsync(ObjectId head, CancellationToken cancellationToken)
    {
        var chain = new List<TreeManifest>();
        var seen = new HashSet<ObjectId>();
        for (ObjectId? next = head; next is { } id;)
        {
            if (!seen.Add(id))
            {
                return FolderAccountNames.Unread("its tree's chain runs back on itself");
            }

            byte[]? record;
            try
            {
                record = await read(id, cancellationToken).ConfigureAwait(false);
            }
            catch (IOException)
            {
                return FolderAccountNames.Unread(TreeUnread);
            }

            if (record is null)
            {
                return FolderAccountNames.Unread(TreeUnread);
            }

            TreeManifest tree;
            try
            {
                tree = TreeManifestCodec.Decode(record);
            }
            catch (FormatException)
            {
                return FolderAccountNames.Unread(TreeUnread);
            }

            chain.Add(tree);
            next = tree.Continuation;
        }

        try
        {
            return FolderAccountNames.Of(TreeChain.AccountNamesOf(chain));
        }
        catch (FormatException)
        {
            return FolderAccountNames.Unread("its tree gives one account two names");
        }
    }
}
