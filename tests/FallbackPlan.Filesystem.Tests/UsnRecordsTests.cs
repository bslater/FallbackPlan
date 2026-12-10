using System.Buffers.Binary;
using System.Runtime.InteropServices;
using System.Text;
using FallbackPlan.Filesystem.Local;

namespace FallbackPlan.Filesystem.Tests;

/// <summary>
/// How a read of a Windows change journal is taken apart, and which folders
/// its records name (ADR-0187, FR-SNP-011). A read's buffer is the next
/// record's number and then records of version 2, or of version 3 as ReFS
/// writes them with 128-bit identities (ADR-0187 Amendment 1), each
/// eight-byte aligned and as long as it says. A record of any other version,
/// or one that runs past the buffer, makes the read unreadable, so the run
/// walks in full. Every
/// record names the folder holding its entry; a folder's own record names
/// the folder too; an entry deleted is known gone, so that not finding it,
/// or a record from inside it, is not a doubt; a folder whose links changed
/// had its one name removed (ADR-0187 Amendment 4), and a file whose links
/// changed may keep another; and only a file changed in
/// the set's folders is to be opened to find its other names. A file's
/// names are listed by its folders' 64-bit identities, or by their 128-bit
/// ones where the file's own is that wide, and an identity is opened by
/// whichever of the two it needs.
/// </summary>
/// <remarks>
/// The buffers are built here byte by byte, so this runs on every platform:
/// the layout is the journal's, not the machine's.
/// </remarks>
[TestClass]
public sealed class UsnRecordsTests
{
    private const uint DirectoryAttribute = 0x10;
    private const uint DataExtend = 0x2;
    private const uint FileCreate = 0x100;
    private const uint FileDelete = 0x200;
    private const uint SecurityChange = 0x800;
    private const uint HardLinkChange = 0x1_0000;
    private const uint Close = 0x8000_0000;

    [TestMethod]
    public void Parse_ABuffer_ReadsTheNextNumberAndEveryRecord()
    {
        var buffer = Buffer(
            nextUsn: 9_000,
            Record(usn: 8_100, file: 0x11, parent: 0x5, reason: DataExtend, attributes: 0x20, name: "report.docx"),
            Record(usn: 8_200, file: 0x12, parent: 0x5, reason: FileCreate, attributes: DirectoryAttribute, name: "Quarterly"));

        var read = UsnRecords.Parse(buffer);

        Assert.IsNotNull(read);
        Assert.AreEqual(9_000, read.Value.NextUsn);
        Assert.HasCount(2, read.Value.Records);
        Assert.AreEqual(new UsnRecord(8_100, 0x11, 0x5, DataExtend, 0x20, "report.docx"), read.Value.Records[0]);
        Assert.AreEqual(new UsnRecord(8_200, 0x12, 0x5, FileCreate, DirectoryAttribute, "Quarterly"), read.Value.Records[1]);
    }

    [TestMethod]
    public void Parse_ABufferOfNoRecords_ReadsTheNextNumberAlone()
    {
        var read = UsnRecords.Parse(Buffer(nextUsn: 77));

        Assert.IsNotNull(read);
        Assert.AreEqual(77, read.Value.NextUsn);
        Assert.IsEmpty(read.Value.Records);
    }

    [TestMethod]
    public void Parse_AVersion3Record_IsRead()
    {
        var buffer = Buffer(
            nextUsn: 9_000,
            RecordV3(usn: 8_100, file: Wide(0x11), parent: Wide(0x5), reason: DataExtend, attributes: 0x20, name: "report.docx"),
            Record(usn: 8_200, file: 0x12, parent: 0x5, reason: FileCreate, attributes: DirectoryAttribute, name: "Quarterly"));

        var read = UsnRecords.Parse(buffer);

        Assert.IsNotNull(read, "a version 3 record, as ReFS writes, is read");
        Assert.AreEqual(9_000, read.Value.NextUsn);
        Assert.HasCount(2, read.Value.Records);
        var record = read.Value.Records[0];
        Assert.AreEqual(Wide(0x11), record.FileId, "all 128 bits of the file's identity");
        Assert.AreEqual(Wide(0x5), record.ParentId, "all 128 bits of its folder's");
        Assert.AreEqual(8_100, record.Usn);
        Assert.AreEqual(DataExtend, record.Reason);
        Assert.AreEqual(0x20u, record.Attributes);
        Assert.AreEqual("report.docx", record.Name);
        Assert.AreEqual("Quarterly", read.Value.Records[1].Name, "a version 2 record after it");
    }

    [TestMethod]
    public void Parse_ARecordOfAnotherVersion_IsNotRead()
    {
        // Version 4 carries ranges of a file rather than a change to it, and
        // the reader asks for none.
        var record = Record(usn: 1, file: 0x11, parent: 0x5, reason: DataExtend, attributes: 0x20, name: "a.txt");
        BinaryPrimitives.WriteUInt16LittleEndian(record.AsSpan(4), 4);

        Assert.IsNull(UsnRecords.Parse(Buffer(nextUsn: 2, record)));
    }

    [TestMethod]
    public void Parse_ARecordRunningPastTheBuffer_IsNotRead()
    {
        var record = Record(usn: 1, file: 0x11, parent: 0x5, reason: DataExtend, attributes: 0x20, name: "a.txt");
        BinaryPrimitives.WriteUInt32LittleEndian(record, (uint)record.Length + 8);

        Assert.IsNull(UsnRecords.Parse(Buffer(nextUsn: 2, record)));
    }

    [TestMethod]
    public void Parse_ANameRunningPastItsRecord_IsNotRead()
    {
        var record = Record(usn: 1, file: 0x11, parent: 0x5, reason: DataExtend, attributes: 0x20, name: "a.txt");
        BinaryPrimitives.WriteUInt16LittleEndian(record.AsSpan(56), 200);

        Assert.IsNull(UsnRecords.Parse(Buffer(nextUsn: 2, record)));
    }

    [TestMethod]
    public void FileIdDescriptor_HasTheNativeLayout()
    {
        // FILE_ID_DESCRIPTOR (winbase.h): a DWORD size, a FILE_ID_TYPE, then
        // a union whose widest member is sixteen bytes, aligned to eight.
        Assert.AreEqual(24, Marshal.SizeOf<FileIdDescriptor>());
        Assert.AreEqual(8, Marshal.OffsetOf<FileIdDescriptor>(nameof(FileIdDescriptor.FileId)).ToInt32());
        Assert.AreEqual(16, Marshal.OffsetOf<FileIdDescriptor>(nameof(FileIdDescriptor.FileIdHigh)).ToInt32());
    }

    [TestMethod]
    public void FileIdDescriptor_OpensAnIdentityBy64BitsWhereItFits_AndByAll128WhereItDoesNot()
    {
        var narrow = FileIdDescriptor.For(0x11);
        Assert.AreEqual(FileIdDescriptor.FileIdType, narrow.Type, "an NTFS identity");
        Assert.AreEqual(0x11ul, narrow.FileId);
        Assert.AreEqual(0ul, narrow.FileIdHigh);

        var wide = FileIdDescriptor.For(Wide(0x11));
        Assert.AreEqual(FileIdDescriptor.ExtendedFileIdType, wide.Type, "a ReFS identity");
        Assert.AreEqual(0x11ul, wide.FileId, "its low half first");
        Assert.AreEqual((ulong)(Wide(0x11) >> 64), wide.FileIdHigh);
        Assert.AreEqual(24u, wide.Size);
    }

    [TestMethod]
    public void Changes_AFilesRecord_NamesTheFolderHoldingIt_AndTheFile()
    {
        var changes = new JournalChanges();
        changes.Add(new UsnRecord(1, 0x11, 0x5, DataExtend, 0x20, "report.docx"));

        CollectionAssert.AreEquivalent(new UInt128[] { 0x5 }, changes.Folders.ToArray());
        CollectionAssert.AreEquivalent(new UInt128[] { 0x11 }, changes.Files.ToArray(), "a file may have other names, in other folders");
        Assert.IsEmpty(changes.Gone);
    }

    [TestMethod]
    public void Changes_OnlyAFileChangedInTheSetsFolders_IsToBeOpened()
    {
        var changes = new JournalChanges();
        changes.Add(new UsnRecord(1, 0x11, 0x5, DataExtend, 0x20, "ours.txt"));
        changes.Add(new UsnRecord(2, 0x21, 0x7, DataExtend, 0x20, "another-programs.tmp"));
        changes.Add(new UsnRecord(3, 0x31, 0x7, FileCreate, 0x20, "moved-in.txt"));
        changes.Add(new UsnRecord(4, 0x31, 0x5, FileCreate, 0x20, "moved-in.txt"));

        CollectionAssert.AreEquivalent(
            new UInt128[] { 0x11, 0x31 }, changes.FilesIn(folder => folder == 0x5).ToArray(),
            "a file with any name in the set's folders, and no other");
    }

    [TestMethod]
    public void Changes_AFoldersRecord_NamesTheFolder_AndTheFolderHoldingIt()
    {
        var changes = new JournalChanges();
        changes.Add(new UsnRecord(1, 0x12, 0x5, SecurityChange, DirectoryAttribute, "Quarterly"));

        CollectionAssert.AreEquivalent(new UInt128[] { 0x5, 0x12 }, changes.Folders.ToArray());
        Assert.IsEmpty(changes.Files);
    }

    [TestMethod]
    public void Changes_AnEntryDeleted_IsKnownGone()
    {
        var changes = new JournalChanges();
        changes.Add(new UsnRecord(1, 0x13, 0x12, FileDelete, 0x20, "inside.txt"));
        changes.Add(new UsnRecord(2, 0x12, 0x5, FileDelete, DirectoryAttribute, "Quarterly"));

        // Neither will be found, and neither need be: the folder that held
        // the deleted folder is named.
        CollectionAssert.AreEquivalent(new UInt128[] { 0x12, 0x13 }, changes.Gone.ToArray());
        Assert.Contains((UInt128)0x5, changes.Folders);
    }

    [TestMethod]
    public void Changes_AFolderWhoseNameWasRemoved_IsKnownUnnamed_AndAFileWhoseLinksChangedIsNot()
    {
        // ReFS records a folder deleted while another handle holds it open as
        // the removal of its one name, and records no deletion of it after.
        // A file whose links change may keep another name.
        var changes = new JournalChanges();
        changes.Add(new UsnRecord(1, 0x12, 0x5, Close | HardLinkChange, DirectoryAttribute, "inner"));
        changes.Add(new UsnRecord(2, 0x13, 0x5, Close | HardLinkChange, 0x20, "linked.txt"));

        CollectionAssert.AreEquivalent(new UInt128[] { 0x12 }, changes.Unnamed.ToArray());
        Assert.IsEmpty(changes.Gone, "neither is known deleted");
        Assert.Contains((UInt128)0x5, changes.Folders, "the folder that held the name is named");
    }

    [TestMethod]
    public void HardLinks_TheFolderHoldingEachName_IsRead()
    {
        var links = Links((0x5, "a.txt"), (0x9, "a-too.txt"));

        CollectionAssert.AreEqual(new ulong[] { 0x5, 0x9 }, HardLinks.ParentsOf(links)!.ToArray());
    }

    [TestMethod]
    public void HardLinks_AnEntryPastTheBuffer_IsNotRead()
    {
        var links = Links((0x5, "a.txt"), (0x9, "a-too.txt"));
        BinaryPrimitives.WriteUInt32LittleEndian(links.AsSpan(4), 3);

        Assert.IsNull(HardLinks.ParentsOf(links), "three entries said, two there");
        Assert.IsNull(HardLinks.ParentsOf(links.AsSpan(0, 12)), "an entry cut short");
    }

    [TestMethod]
    public void HardLinks_TheFolderHoldingEachName_IsReadByItsFullIdentity()
    {
        var links = LinksFullIds((Wide(0x5), "a.txt"), (Wide(0x9), "a-too.txt"));

        CollectionAssert.AreEqual(new[] { Wide(0x5), Wide(0x9) }, HardLinks.ParentsOfFullIds(links)!.ToArray());
    }

    [TestMethod]
    public void HardLinks_AFullIdentityEntryPastTheBuffer_IsNotRead()
    {
        var links = LinksFullIds((Wide(0x5), "a.txt"), (Wide(0x9), "a-too.txt"));
        BinaryPrimitives.WriteUInt32LittleEndian(links.AsSpan(4), 3);

        Assert.IsNull(HardLinks.ParentsOfFullIds(links), "three entries said, two there");
        Assert.IsNull(HardLinks.ParentsOfFullIds(links.AsSpan(0, 20)), "an entry cut short");
    }

    /// <summary>
    /// A <c>FILE_LINKS_FULL_ID_INFORMATION</c>: bytes needed, entries, then
    /// each <c>FILE_LINK_ENTRY_FULL_ID_INFORMATION</c>, its next entry's
    /// offset, the folder's sixteen-byte identity straight after it, the
    /// name's length and the name, eight-byte aligned, the last with no next.
    /// </summary>
    private static byte[] LinksFullIds(params (UInt128 Parent, string Name)[] names)
    {
        var entries = names.Select(name =>
        {
            var nameBytes = Encoding.Unicode.GetBytes(name.Name);
            var entry = new byte[(24 + nameBytes.Length + 7) / 8 * 8];
            BinaryPrimitives.WriteUInt128LittleEndian(entry.AsSpan(4), name.Parent);
            BinaryPrimitives.WriteUInt32LittleEndian(entry.AsSpan(20), (uint)nameBytes.Length);
            nameBytes.CopyTo(entry, 24);
            return entry;
        }).ToList();
        for (var i = 0; i < entries.Count - 1; i++)
        {
            BinaryPrimitives.WriteUInt32LittleEndian(entries[i], (uint)entries[i].Length);
        }

        var buffer = new List<byte>(new byte[8]);
        entries.ForEach(buffer.AddRange);
        var bytes = buffer.ToArray();
        BinaryPrimitives.WriteUInt32LittleEndian(bytes, (uint)bytes.Length);
        BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(4), (uint)entries.Count);
        return bytes;
    }

    /// <summary>
    /// A <c>FILE_LINKS_INFORMATION</c>: bytes needed, entries, then each
    /// <c>FILE_LINK_ENTRY_INFORMATION</c> eight-byte aligned, the last
    /// with no next.
    /// </summary>
    private static byte[] Links(params (ulong Parent, string Name)[] names)
    {
        var entries = names.Select(name =>
        {
            var nameBytes = Encoding.Unicode.GetBytes(name.Name);
            var entry = new byte[(20 + nameBytes.Length + 7) / 8 * 8];
            BinaryPrimitives.WriteUInt64LittleEndian(entry.AsSpan(8), name.Parent);
            BinaryPrimitives.WriteUInt32LittleEndian(entry.AsSpan(16), (uint)nameBytes.Length);
            nameBytes.CopyTo(entry, 20);
            return entry;
        }).ToList();
        for (var i = 0; i < entries.Count - 1; i++)
        {
            BinaryPrimitives.WriteUInt32LittleEndian(entries[i], (uint)entries[i].Length);
        }

        var buffer = new List<byte>(new byte[8]);
        entries.ForEach(buffer.AddRange);
        var bytes = buffer.ToArray();
        BinaryPrimitives.WriteUInt32LittleEndian(bytes, (uint)bytes.Length);
        BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(4), (uint)entries.Count);
        return bytes;
    }

    private static byte[] Buffer(long nextUsn, params byte[][] records)
    {
        var buffer = new List<byte>(BitConverter.GetBytes(nextUsn));
        foreach (var record in records)
        {
            buffer.AddRange(record);
        }

        return [.. buffer];
    }

    /// <summary>An identity ReFS might give: the low half <paramref name="low"/>, the high half not zero.</summary>
    private static UInt128 Wide(ulong low) => new(0x0000_0001_0000_0042, low);

    /// <summary>
    /// A <c>USN_RECORD_V3</c>: 76 bytes, the two identities sixteen bytes
    /// each and everything after them moved on to make room, then the name,
    /// padded to eight.
    /// </summary>
    private static byte[] RecordV3(long usn, UInt128 file, UInt128 parent, uint reason, uint attributes, string name)
    {
        var nameBytes = Encoding.Unicode.GetBytes(name);
        var length = (76 + nameBytes.Length + 7) / 8 * 8;
        var record = new byte[length];
        BinaryPrimitives.WriteUInt32LittleEndian(record, (uint)length);
        BinaryPrimitives.WriteUInt16LittleEndian(record.AsSpan(4), 3);
        BinaryPrimitives.WriteUInt16LittleEndian(record.AsSpan(6), 0);
        BinaryPrimitives.WriteUInt128LittleEndian(record.AsSpan(8), file);
        BinaryPrimitives.WriteUInt128LittleEndian(record.AsSpan(24), parent);
        BinaryPrimitives.WriteInt64LittleEndian(record.AsSpan(40), usn);
        BinaryPrimitives.WriteInt64LittleEndian(record.AsSpan(48), 133_000_000_000_000_000);
        BinaryPrimitives.WriteUInt32LittleEndian(record.AsSpan(56), reason);
        BinaryPrimitives.WriteUInt32LittleEndian(record.AsSpan(68), attributes);
        BinaryPrimitives.WriteUInt16LittleEndian(record.AsSpan(72), (ushort)nameBytes.Length);
        BinaryPrimitives.WriteUInt16LittleEndian(record.AsSpan(74), 76);
        nameBytes.CopyTo(record, 76);
        return record;
    }

    /// <summary>A <c>USN_RECORD_V2</c>: 60 bytes, then the name, padded to eight.</summary>
    private static byte[] Record(long usn, ulong file, ulong parent, uint reason, uint attributes, string name)
    {
        var nameBytes = Encoding.Unicode.GetBytes(name);
        var length = (60 + nameBytes.Length + 7) / 8 * 8;
        var record = new byte[length];
        BinaryPrimitives.WriteUInt32LittleEndian(record, (uint)length);
        BinaryPrimitives.WriteUInt16LittleEndian(record.AsSpan(4), 2);
        BinaryPrimitives.WriteUInt16LittleEndian(record.AsSpan(6), 0);
        BinaryPrimitives.WriteUInt64LittleEndian(record.AsSpan(8), file);
        BinaryPrimitives.WriteUInt64LittleEndian(record.AsSpan(16), parent);
        BinaryPrimitives.WriteInt64LittleEndian(record.AsSpan(24), usn);
        BinaryPrimitives.WriteInt64LittleEndian(record.AsSpan(32), 133_000_000_000_000_000);
        BinaryPrimitives.WriteUInt32LittleEndian(record.AsSpan(40), reason);
        BinaryPrimitives.WriteUInt32LittleEndian(record.AsSpan(52), attributes);
        BinaryPrimitives.WriteUInt16LittleEndian(record.AsSpan(56), (ushort)nameBytes.Length);
        BinaryPrimitives.WriteUInt16LittleEndian(record.AsSpan(58), 60);
        nameBytes.CopyTo(record, 60);
        return record;
    }
}
