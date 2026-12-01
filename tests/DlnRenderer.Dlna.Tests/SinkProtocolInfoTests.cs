using DlnRenderer.Dlna.AvTransport;
using DlnRenderer.Dlna.Soap;
using DlnRenderer.Dlna.Tests.Support;
using System.Xml.Linq;

namespace DlnRenderer.Dlna.Tests;

/// <summary>
/// Keeps the advertised sink list honest (stage D, D2).
/// </summary>
/// <remarks>
/// The list used to claim 392 formats: audio codecs under a <c>video/*</c> MIME, containers no
/// decoder handled (RealMedia, MIDI, ATRAC3, QCELP), DRM-protected profiles and still images the
/// renderer cannot show. It was cut once to what libmpv really played, and cut again when the
/// engine became Media Foundation, which cannot open FLV or SWF at all.
/// <para>
/// The second cut is deliberately conservative: it declares the baseline a clean Windows plays
/// without optional Store codec extensions. HEVC, AV1, VP9, MPEG-2 and Vorbis do play when the
/// matching extension is installed, but a control point picks from this list - declaring them would
/// hand control points formats that fail on most machines.
/// </para>
/// </remarks>
public class SinkProtocolInfoTests
{
    private static string Sink()
    {
        var service = new ConnectionManagerService();
        var document = XDocument.Parse(service.Handle(
            SoapBody.Parse(SoapNamespaces.ConnectionManagerServiceType, "GetProtocolInfo")));
        var body = document.Root!.Elements().Single(e => e.Name.LocalName == "Body");
        var response = body.Elements().Single();
        return response.Elements().Single(e => e.Name.LocalName == "Sink").Value;
    }

    [Fact]
    public void Every_measured_playable_format_is_still_declared()
    {
        var sink = Sink();

        // One entry per container that tools/media-compat measured as playable; removing any of
        // these would silently make real files un-castable.
        string[] required =
        [
            "http-get:*:video/mp4",
            "http-get:*:video/x-matroska",
            "http-get:*:video/quicktime",
            "http-get:*:audio/mpeg",
            "http-get:*:audio/mp4",
            "http-get:*:audio/flac",
            "http-get:*:audio/wav",
        ];

        foreach (var entry in required)
        {
            Assert.Contains(entry, sink, StringComparison.OrdinalIgnoreCase);
        }
    }

    [Fact]
    public void Undecodable_and_mislabelled_formats_are_not_declared()
    {
        var sink = Sink();

        string[] forbidden =
        [
            // Audio content declared with a video/* MIME.
            "video/mp3", "video/mpeg3", "video/wma", "video/x-ms-wma", "video/wav", "video/m4a",
            "video/flac", "video/aiff", "video/ape", "video/aac", "video/ac3",
            // No decoder exists in libavcodec (RealMedia, MIDI, ATRAC3, QCELP).
            "video/rm", "video/x-rm", "video/rmvb", "video/x-rmvb", "video/x-pn-realvideo",
            "audio/ra", "audio/x-ra", "audio/x-realaudio", "audio/vnd.rn-realaudio",
            "audio/midi", "audio/x-midi", "audio/mid", "audio/x-atrac3", "audio/vnd.qcelp",
            // Placeholder values copied from another device.
            "video/unknown", "audio/unknown",
            // Containers Media Foundation cannot open at all: measured 0xC00D36C4 on the project's
            // own fixtures. Declaring them made phones push files that could only fail.
            "video/x-flv", "video/flv", "video/f4v", "video/swf", "video/x-swf", "application/x-shockwave-flash",
            // Decodable only with optional Store extensions, so not safe to promise.
            "video/ogg", "audio/ogg", "audio/x-ogg", "audio/opus", "audio/vorbis",
            "audio/x-ms-wma", "video/x-ms-wmv", "video/x-ms-asf", "video/x-msvideo",
        ];

        foreach (var entry in forbidden)
        {
            // Match the MIME as a whole field, so "video/mp3" cannot hide behind "video/mp3x".
            Assert.DoesNotContain(
                $":{entry}:",
                sink,
                StringComparison.OrdinalIgnoreCase);
        }
    }

    [Fact]
    public void No_drm_protected_profile_is_declared()
    {
        var sink = Sink();

        // The renderer cannot decrypt DRM content; claiming those profiles makes a control point
        // offer a cast that is guaranteed to fail.
        Assert.DoesNotContain("WMDRM_", sink, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void Still_images_are_declared_now_that_a_picture_can_be_shown()
    {
        var sink = Sink();

        // This started as "not declared until there is a slideshow": the old engine showed a still
        // frame and ended it immediately, which looked like a broken cast. The picture is now drawn
        // by a XAML Image element instead of the player, so it stays up and the declaration is true.
        // The test is inverted rather than deleted because the invariant still matters - the list must
        // not promise photo support unless something actually displays a photo.
        foreach (var mime in new[] { "image/jpeg", "image/png", "image/gif", "image/bmp" })
        {
            Assert.Contains($":{mime}:", sink, StringComparison.OrdinalIgnoreCase);
        }
    }
}
