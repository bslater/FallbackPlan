using Bodu;

namespace FallbackPlan.Domain;

/// <summary>
/// Writes an entry's captured metadata back onto what a restore made of it,
/// by the rule every way of restoring holds to (<see cref="MetadataRules"/>;
/// ADR-0149): the executor, the command line's single-file restore and
/// the recovery tool alike (ADR-0150).
/// </summary>
/// <param name="target">What the restore's target lets it write back.</param>
public sealed class MetadataWriter(MetadataTarget target)
{
    /// <summary>The owners' names this writer has resolved, so a tree of one owner asks the system once.</summary>
    private readonly Dictionary<string, uint?> _owners = new(StringComparer.Ordinal);

    /// <summary>The groups' names this writer has resolved.</summary>
    private readonly Dictionary<string, uint?> _groups = new(StringComparer.Ordinal);

    /// <summary>The SIDs this writer has asked the machine whether it knows.</summary>
    private readonly Dictionary<string, bool> _accounts = new(StringComparer.Ordinal);

    /// <summary>
    /// Gives the file, folder or link at <paramref name="destination"/> the
    /// captured <paramref name="flags"/> the target sets on
    /// <paramref name="kind"/>, and answers which it carries now (ADR-0180
    /// Amendment 4).
    /// </summary>
    /// <remarks>
    /// Apart from <see cref="Write"/>, and after it: an immutable file or
    /// folder refuses every write that would follow, its times included, and
    /// an immutable or append-only file refuses a further name, so a caller
    /// sets flags once nothing more is to be written onto the entry or made
    /// of it. A flag the target does not set is not asked for, so nothing is
    /// asked where none is.
    /// </remarks>
    /// <param name="destination">What the restore landed or made.</param>
    /// <param name="flags">The flags it was captured with.</param>
    /// <param name="kind">What it is.</param>
    public FileFlagBits WriteFlags(string destination, FileFlagBits flags, EntryKind kind)
    {
        ThrowHelper.ThrowIfNullOrEmpty(destination);

        var settable = kind == EntryKind.Symlink ? target.SettableLinkFlags : target.SettableFlags;
        var asked = flags & settable;
        return asked == FileFlagBits.None ? FileFlagBits.None : target.Flags.Apply(destination, asked, kind) & asked;
    }

    /// <summary>
    /// Writes back what the target takes of <paramref name="metadata"/> onto
    /// the file landed, the folder made or the symlink made at
    /// <paramref name="destination"/>, as <paramref name="kind"/> says, one
    /// attribute at a time, and answers which writes landed, and which
    /// extended attributes were left and why.
    /// </summary>
    /// <remarks>
    /// <para>
    /// The order is fixed by what each write disturbs. Ownership goes first:
    /// giving a file to another owner or group clears its set-user-id and
    /// set-group-id bits and strips its file capabilities, so the permissions
    /// and the extended attributes have to follow it, and the permissions
    /// keep a set-id bit only where its owner or group landed. Owner and
    /// group go in one call where the account may give both, and apart
    /// wherever it may not or that call is refused. Extended
    /// attributes go on before the permissions, because a captured mode that
    /// takes away the owner's write permission would refuse the owner's own
    /// attributes, and an ACL sets the mode's group bits that the
    /// permissions then set as captured. Permissions change no time.
    /// Modification and access times follow, both in one call on Linux and
    /// macOS. The creation time goes last. On macOS a modification time set
    /// earlier than the creation time makes the volume move the creation
    /// time back to it; written last, the captured creation time is the last
    /// word. On Windows the security descriptor
    /// follows, because its DACL may take from this account the access the
    /// writes before it need, and the attribute bits go on last, because a
    /// read-only file refuses those writes and writing a descriptor sets the
    /// archive bit. A folder is
    /// written through the folder's own calls, which Windows needs to open
    /// one for its times.
    /// </para>
    /// <para>
    /// An owner or group is attempted wherever its name resolves, whatever
    /// the plan predicted, and the platform decides: the receipt records
    /// that. So is each extended attribute the rule does not withhold
    /// (<c>MetadataRules.Judged</c>); any that is withheld or refused leaves
    /// extended attributes not applied, and the detail names it. A Linux ACL
    /// that names accounts by number, restored where this installation did
    /// not capture it, is written translated by <paramref name="names"/>, the
    /// names its folder gives those numbers, where every one is an account
    /// or group of its own here, and withheld otherwise; given no names, it
    /// is withheld (ADR-0234 §3). A write that fails, a name that resolves to
    /// nothing, or a time no file can carry is that attribute not applied,
    /// never the item failed.
    /// </para>
    /// <para>
    /// Where the file's captured ACL did not come back, its group is given
    /// no more than the ACL gave it (<see cref="MetadataRules.WithoutAcl"/>),
    /// and its permissions are then not those captured.
    /// </para>
    /// <para>
    /// A symlink takes the same writes in the same order, each by a call that
    /// changes the link itself (ADR-0101). .NET's permission setter follows a
    /// link and would write onto whatever it points at, and its time setters
    /// promise nothing either way, so a link's permissions and times go
    /// through <see cref="SymlinkMetadata"/>, as does its creation time, on
    /// macOS and Windows, the platforms with a call for it. Its owner, group
    /// and extended attributes are written by calls that never follow one.
    /// On Windows a link takes its times, its security descriptor and its
    /// attribute bits, each through a handle on the link. Linux gives
    /// every link the same permissions and has no call to change them, so
    /// there a link's captured ones are written by nothing and land only where
    /// they are those (<see cref="MetadataRules.LinkPermissionsLand"/>).
    /// </para>
    /// </remarks>
    /// <param name="destination">What the restore landed or made.</param>
    /// <param name="metadata">What was captured with it.</param>
    /// <param name="kind">What it is.</param>
    /// <param name="names">
    /// What its folder names the accounts and groups its Linux ACLs name by
    /// number, a folder's own by its own tree: read where a restore
    /// translates an ACL (<see cref="MetadataRules.TranslatesAcls"/>), and
    /// null where it read none.
    /// </param>
    public MetadataWritten Write(
        string destination, EntryMetadata metadata, EntryKind kind = EntryKind.File, FolderAccountNames? names = null)
    {
        ThrowHelper.ThrowIfNullOrEmpty(destination);
        ThrowHelper.ThrowIfNull(metadata);

        var applied = CapturedMetadata.None;
        var link = kind == EntryKind.Symlink;
        FileSystemInfo landed = kind == EntryKind.DirectoryPlaceholder ? new DirectoryInfo(destination) : new FileInfo(destination);

        if (target.SupportsPosixMetadata && !OperatingSystem.IsWindows() && target.Account is { } account)
        {
            var userId = metadata.OwnerName is { } owner ? Resolve(AccountNameKind.LinuxAccount, owner) : null;
            var groupId = metadata.GroupName is { } group ? Resolve(AccountNameKind.LinuxGroup, group) : null;

            // One call where the account's rule lets it give both, which a
            // refusal of either refuses whole. Apart otherwise, and wherever
            // that call is refused, so a refused owner does not take with it
            // a group the account may give.
            if (userId is { } user && groupId is { } given
                && account.MayGiveTo(user) && account.MayGiveToGroup(given)
                && FileOwnership.TrySetOwnerAndGroup(destination, user, given))
            {
                applied |= CapturedMetadata.Owner | CapturedMetadata.Group;
            }
            else
            {
                if (userId is { } apart && FileOwnership.TrySetOwner(destination, apart))
                {
                    applied |= CapturedMetadata.Owner;
                }

                if (groupId is { } apartGroup && FileOwnership.TrySetGroup(destination, apartGroup))
                {
                    applied |= CapturedMetadata.Group;
                }
            }
        }

        // Each alone, so a refusal leaves the rest. The access ACL is
        // remembered, because the permissions depend on whether it landed.
        // Where the target keeps streams and no attributes, a file's and a
        // folder's go on as streams of the same names, before the times a
        // stream moves.
        var native = target.SupportsExtendedAttributes && ExtendedAttributes.CanSet;
        var asStreams = MetadataRules.KeepsAttributesAsStreams(kind, target.SupportsAlternateStreams, native);
        var writes = native || asStreams;
        var left = new List<(string Name, string Why)>();
        ExtendedAttributeEntry? acl = null;
        var aclLanded = false;

        var streams = asStreams ? MetadataRules.AsStreams(metadata) : null;
        for (var at = 0; at < metadata.ExtendedAttributes.Count; at++)
        {
            var attribute = metadata.ExtendedAttributes[at];
            var isAcl = MetadataRules.IsAccessAcl(attribute.Name.Span);
            var why = streams is not null
                ? streams[at] is { Stream: { } stream } ? target.Streams.Write(destination, stream, attribute.Value.Span) : streams[at].Why
                : !native ? null : WriteAttribute(attribute);
            var landedHere = writes && why is null;
            if (writes && !landedHere)
            {
                left.Add((System.Text.Encoding.UTF8.GetString(attribute.Name.Span), why!));
            }

            if (isAcl)
            {
                (acl, aclLanded) = (attribute, landedHere);
            }
        }

        if (writes && metadata.ExtendedAttributes.Count > 0 && left.Count == 0)
        {
            applied |= CapturedMetadata.ExtendedAttributes;
        }

        if (target.SupportsPosixMetadata && metadata.PosixMode is { } mode && !OperatingSystem.IsWindows())
        {
            // A set-id bit whose owner or group did not land is dropped, and
            // so is any group permission only an ACL that did not land gave,
            // so the mode that lands is not the one captured.
            var permitted = MetadataRules.PermittedMode(mode, applied);
            if (acl is not null && !aclLanded)
            {
                permitted = MetadataRules.WithoutAcl(permitted, acl);
            }

            var lands = !link
                ? Wrote(() => landed.UnixFileMode = (UnixFileMode)permitted)
                : SymlinkMetadata.CanSetPermissions
                    ? SymlinkMetadata.TrySetPermissions(destination, permitted)
                    : MetadataRules.LinkPermissionsLand(permitted);
            if (lands && permitted == (mode & 0xFFF))
            {
                applied |= CapturedMetadata.PosixMode;
            }
        }

        // Before the times, since compressing or expanding rewrites a file's
        // clusters, and before the descriptor and the bits, which may take
        // the access it needs.
        string? compressionDetail = null;
        if (target.SupportsCompression
            && !link
            && metadata.FileAttributes is { } kept
            && target.Compression.Apply(destination, (kept & MetadataRules.CompressedFileAttribute) != 0) is { } refused)
        {
            compressionDetail = $"compression not applied ({refused})";
        }

        // Both times in one call, onto the entry itself: a link's wherever
        // the platform has a call for it, and a file's or a folder's where
        // Linux and macOS have one. Windows sets a file's and a folder's
        // through .NET, one at a time.
        var modifiedAt = FileTimes.FromUnixMilliseconds(metadata.ModifiedAt);
        var accessedAt = FileTimes.FromUnixMilliseconds(metadata.AccessedAt);
        if (link || FileTimes.CanSetBothTimesAtOnce)
        {
            if ((modifiedAt ?? accessedAt) is not null
                && (link
                    ? SymlinkMetadata.TrySetTimes(destination, modifiedAt, accessedAt)
                    : FileTimes.TrySetTimes(destination, modifiedAt, accessedAt)))
            {
                applied |= (modifiedAt is null ? CapturedMetadata.None : CapturedMetadata.ModifiedAt)
                    | (accessedAt is null ? CapturedMetadata.None : CapturedMetadata.AccessedAt);
            }
        }
        else
        {
            if (modifiedAt is { } modified && Wrote(() => landed.LastWriteTimeUtc = modified))
            {
                applied |= CapturedMetadata.ModifiedAt;
            }

            if (accessedAt is { } accessed && Wrote(() => landed.LastAccessTimeUtc = accessed))
            {
                applied |= CapturedMetadata.AccessedAt;
            }
        }

        if (target.SupportsCreationTimes
            && FileTimes.FromUnixMilliseconds(metadata.CreatedAt) is { } created
            && (link ? SymlinkMetadata.TrySetCreationTime(destination, created) : FileTimes.TrySetCreationTime(destination, created)))
        {
            applied |= CapturedMetadata.CreatedAt;
        }

        // After the times and streams, because a DACL may take from this
        // account the access they need. A SID names the account it meant only
        // where this machine or its domain issued it, so a descriptor naming
        // one this machine does not know would hand the file to nobody's
        // access; it is not written, and the file keeps its folder's. The
        // restore privilege is enabled only for a write refused without it,
        // so a file given its own account's owner never runs under it. An
        // audit list is written only by an account holding the security
        // privilege, and only where the machine knows every account it
        // audits; otherwise the rest lands and the audit list is named. It
        // grants nothing, so it holds back nothing else.
        string? descriptorDetail = null;
        if (target.SupportsSecurityDescriptors && OperatingSystem.IsWindows()
            && metadata.WindowsSecurityDescriptor is { IsEmpty: false } descriptor)
        {
            var read = WindowsSecurityDescriptor.Read(descriptor.Span);
            var strangers = read?.Accounts.Where(account => !Known(account)).ToList() ?? [];
            var unaudited = read?.AuditedAccounts.Where(account => !Known(account)).ToList() ?? [];
            var audit = target.HoldsSecurityPrivilege && unaudited.Count == 0;
            if (read is null)
            {
                descriptorDetail = "security descriptor not applied: it does not read as one";
            }
            else if (strangers.Count > 0)
            {
                descriptorDetail = $"security descriptor not applied: it names {string.Join(", ", strangers)}, which this machine does not know";
            }
            else if (WindowsSecurity.TryWrite(destination, descriptor.Span, read, withOwner: true, withAuditList: audit, link: link)
                || (target.HoldsRestorePrivilege
                    && WindowsSecurity.TryWrite(
                        destination, descriptor.Span, read, withOwner: true, withRestorePrivilege: true, withAuditList: audit, link: link)))
            {
                if (read.SaclPresent && !audit)
                {
                    descriptorDetail = unaudited.Count > 0
                        ? $"security descriptor's audit list not applied: it names {string.Join(", ", unaudited)}, which this "
                            + "machine does not know; its owner, group and access control list were"
                        : "security descriptor's audit list not applied: writing it needs SeSecurityPrivilege, "
                            + "which the account does not hold; its owner, group and access control list were";
                }
                else
                {
                    applied |= CapturedMetadata.SecurityDescriptor;
                }
            }
            else
            {
                descriptorDetail = read.DaclPresent && WindowsSecurity.TryWrite(destination, descriptor.Span, read, withOwner: false, link: link)
                    ? "security descriptor's owner and group not applied (refused by the target)"
                        + (read.SaclPresent ? ", nor its audit list" : "") + "; its access control list was"
                    : "security descriptor not applied (refused by the target)";
            }
        }

        // Last, because a read-only file refuses the writes before it, and
        // writing a descriptor sets the archive bit. A DACL that withholds the
        // right to write attributes from this account leaves them unwritten.
        // Off Windows .NET maps these bits onto permissions and flags of its
        // own, so none is written there whatever a target says.
        string? unsetDetail = null;
        if (target.SupportsFileAttributes && OperatingSystem.IsWindows() && metadata.FileAttributes is { } bits)
        {
            // Nothing compresses a link, so its compressed bit is named.
            var unset = MetadataRules.UnsetFileAttributes(bits, target.SupportsCompression && !link);
            if ((link
                    ? SymlinkMetadata.TrySetAttributes(destination, bits)
                    : Wrote(() => File.SetAttributes(destination, (FileAttributes)MetadataRules.FileAttributesToSet(
                        (uint)File.GetAttributes(destination), bits))))
                && unset.Count == 0
                && compressionDetail is null)
            {
                applied |= CapturedMetadata.FileAttributes;
            }

            if (unset.Count > 0)
            {
                unsetDetail = $"file attribute(s) not applied: {string.Join(", ", unset)} (not set by a restore)";
            }
        }

        var attributesDetail = left.Count == 0
            ? null
            : "extended attribute(s) not applied: " + string.Join("; ", left
                .GroupBy(entry => entry.Why, StringComparer.Ordinal)
                .Select(reason => $"{string.Join(", ", reason.Select(entry => entry.Name))} ({reason.Key})"));
        var details = new[] { attributesDetail, unsetDetail, compressionDetail, descriptorDetail }.OfType<string>().ToList();
        return new MetadataWritten(applied, details.Count == 0 ? null : string.Join("; ", details));

        static bool Wrote(Action write)
        {
            try
            {
                write();
                return true;
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
                return false;
            }
        }

        string? WriteAttribute(ExtendedAttributeEntry attribute)
        {
            var (value, withheld) = MetadataRules.Judged(attribute, target, link, names, Resolve);
            return withheld ?? (ExtendedAttributes.TrySet(destination, attribute.Name.Span, value.Span) ? null : "refused by the target");
        }

        bool Known(string account)
        {
            if (!_accounts.TryGetValue(account, out var known))
            {
                _accounts[account] = known = target.KnowsAccount(account);
            }

            return known;
        }
    }

    /// <summary>
    /// The number a captured account's or group's name has on the target,
    /// through the account the restore runs as where the target has one and
    /// the platform's lookup otherwise, asked once a name.
    /// </summary>
    /// <param name="kind">Whether it names an account or a group.</param>
    /// <param name="name">The name.</param>
    private uint? Resolve(AccountNameKind kind, string name)
    {
        var (known, resolve) = kind == AccountNameKind.LinuxAccount
            ? (_owners, target.Account?.ResolveUser ?? FileOwnership.UserId)
            : (_groups, target.Account?.ResolveGroup ?? FileOwnership.GroupId);
        if (!known.TryGetValue(name, out var id))
        {
            known[name] = id = resolve(name);
        }

        return id;
    }
}

/// <summary>What the metadata writes for one file, folder or symlink did.</summary>
/// <param name="Applied">The attributes that landed as captured.</param>
/// <param name="Detail">Which extended attributes were left and why, or null when none was.</param>
public readonly record struct MetadataWritten(CapturedMetadata Applied, string? Detail);
