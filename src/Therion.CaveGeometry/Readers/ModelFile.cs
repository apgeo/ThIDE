// The result of reading a 3-D model file: either a triangle mesh or a point cloud, in the file's
// own coordinates, plus hints a later stage needs to normalise it (up axis, whether units are known,
// a declared coordinate system), and the options that shape how a point cloud is read.

namespace Therion.CaveGeometry;

/// <summary>The model file formats <see cref="ModelReader"/> understands.</summary>
public enum ModelFileFormat
{
    /// <summary>STL, binary or ASCII.</summary>
    Stl,
    /// <summary>Stanford PLY, ASCII or binary.</summary>
    Ply,
    /// <summary>Wavefront OBJ.</summary>
    Obj,
    /// <summary>Binary glTF 2.0.</summary>
    Glb,
    /// <summary>A text list of points (xyz, pts, csv, txt).</summary>
    Xyz,
    /// <summary>ASPRS LAS point cloud, versions 1.0-1.4.</summary>
    Las,
    /// <summary>LAS compressed with LASzip.</summary>
    Laz,
}

/// <summary>Which axis a file's coordinates take as up.</summary>
public enum ModelUpAxis
{
    /// <summary>+Z is up (the convention of the model files ThIDE writes).</summary>
    Z,
    /// <summary>+Y is up (glTF).</summary>
    Y,
}

/// <summary>A model file as read: exactly one of <see cref="Mesh"/> and <see cref="Points"/> is
/// non-null. Coordinates are exactly as stored: no axis swap, scaling or recentring.</summary>
public sealed record ModelFile
{
    /// <summary>The format the file was read as.</summary>
    public required ModelFileFormat Format { get; init; }

    /// <summary>The triangle mesh, or null when the file is a point cloud.</summary>
    public CaveMesh? Mesh { get; init; }

    /// <summary>The point cloud, or null when the file is a mesh.</summary>
    public CavePointCloud? Points { get; init; }

    /// <summary>True when the file is a point cloud.</summary>
    public bool IsPointCloud => Points is not null;

    /// <summary>The axis the format takes as up: Y for glb (glTF is +Y up), Z otherwise.</summary>
    public ModelUpAxis UpAxisHint { get; init; } = ModelUpAxis.Z;

    /// <summary>True when the file fixes the unit: glb (metres), or a LAS/LAZ whose coordinate system
    /// states it (see <see cref="MetresPerUnit"/>); false for the others.</summary>
    public bool UnitsKnown { get; init; }

    /// <summary>One file unit in metres, when the file states a unit other than by format (LAS/LAZ:
    /// metre 1, foot 0.3048, US survey foot 1200/3937); null otherwise (glb is metres by format).</summary>
    public double? MetresPerUnit { get; init; }

    /// <summary>The coordinate system the file declares, as Therion names it ("EPSG:32634"); null when
    /// it declares none (or one Therion cannot use, such as latitude and longitude).</summary>
    public string? CoordinateSystem { get; init; }

    /// <summary>What a LAS or LAZ file's header says and what reading it kept; null for other formats.</summary>
    public LasFileInfo? Las { get; init; }

    /// <summary>What the reader left out or repaired ("ignored 12 line elements", ...).</summary>
    public IReadOnlyList<string> Warnings { get; init; } = [];
}

/// <summary>How <see cref="ModelReader"/> reads a point cloud. The defaults read everything except
/// LAS/LAZ noise and withheld points.</summary>
public sealed record ModelReadOptions
{
    /// <summary>Keep only the first point (in file order) of every cube of this edge, in metres; 0
    /// keeps every point. LAS/LAZ are thinned as they are read; other point clouds after.</summary>
    public double PointSpacing { get; init; }

    /// <summary>The length of one file unit in metres, to turn <see cref="PointSpacing"/> into file
    /// units; null takes the unit the file states, or metres.</summary>
    public double? MetresPerUnit { get; init; }

    /// <summary>LAS/LAZ: keep points classified as noise (classes 7 and 18).</summary>
    public bool KeepNoise { get; init; }

    /// <summary>LAS/LAZ: keep points flagged as withheld.</summary>
    public bool KeepWithheld { get; init; }

    /// <summary>LAS/LAZ: read the colours.</summary>
    public bool ReadColors { get; init; } = true;

    /// <summary>LAZ: how many chunks are decompressed at once; 0 = one per processor, 1 = in order on
    /// one thread. The points come out the same either way.</summary>
    public int DecodeThreads { get; init; }

    /// <summary>LAZ: decode every field of every point, not only those the reader uses (for checks).</summary>
    internal bool DecodeEveryField { get; init; }
}
