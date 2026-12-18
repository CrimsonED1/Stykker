using System.Runtime.ExceptionServices;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;

namespace StykkerScan.Module;

// Der Scanner über WIA 2.0 (Windows Image Acquisition, "WIA.DeviceManager" – ein COM-Teil von Windows, kein Paket).
// Ohne Dialog: das erste Gerät vom Typ Scanner, das Flachbett, Farbe, die gewünschte Auflösung, die ganze Fläche.
// WIA will einen STA-Thread; jeder Aufruf läuft darum auf einem eigenen.
[SupportedOSPlatform("windows")]
public static class WiaScanner
{
    private const string FormatBmp = "{B96B3CAB-0728-11D3-9D7B-0000F81EF32E}";
    private const string FormatJpeg = "{B96B3CAE-0728-11D3-9D7B-0000F81EF32E}";
    private const int ScannerType = 1;
    // WIA-Eigenschaften des Bild-Elements
    private const int Intent = 6146, ResolutionX = 6147, ResolutionY = 6148, StartX = 6149, StartY = 6150,
        ExtentX = 6151, ExtentY = 6152, BitsPerPixel = 4104;
    private const int IntentColor = 1;

    // Der Name des Scanners, null ohne Scanner
    public static string? DeviceName() => OnSta(() =>
    {
        dynamic manager = Create("WIA.DeviceManager");
        foreach (dynamic info in manager.DeviceInfos)
            if ((int)info.Type == ScannerType) return (string?)Property(info.Properties, "Name");
        return null;
    });

    // Eine Seite scannen. quality: JPEG-Qualität 1–100. previewWidth: Breite der Vorschau in Pixeln.
    public static ScannedPage Scan(int dpi, int quality = 85, int previewWidth = 360) => OnSta(() =>
    {
        dynamic manager = Create("WIA.DeviceManager");
        dynamic? found = null;
        foreach (dynamic info in manager.DeviceInfos)
            if ((int)info.Type == ScannerType) { found = info; break; }
        if (found == null) throw new ScanException("No scanner is connected to this PC.");

        dynamic device = Wia(() => found.Connect());
        try
        {
            dynamic? item = null;
            foreach (dynamic i in device.Items) { item = i; break; }
            if (item == null) throw new ScanException("The scanner offers nothing to scan.");

            Set(item.Properties, Intent, IntentColor);
            Set(item.Properties, BitsPerPixel, 24);
            Set(item.Properties, ResolutionX, dpi);
            Set(item.Properties, ResolutionY, dpi);
            Set(item.Properties, StartX, 0);
            Set(item.Properties, StartY, 0);
            // die ganze Glasfläche bei dieser Auflösung
            SetToMax(item.Properties, ExtentX);
            SetToMax(item.Properties, ExtentY);

            dynamic image = Wia(() => item.Transfer(FormatBmp));
            int width = (int)image.Width, height = (int)image.Height;
            byte[] jpeg = Convert(image, quality, null);
            byte[] preview = Convert(image, 70, previewWidth);
            return new ScannedPage(jpeg, width, height, dpi, preview);
        }
        finally
        {
            Marshal.FinalReleaseComObject(device);
        }
    });

    // Bild nach JPEG (optional verkleinert) über WIA.ImageProcess, Umweg über eine temporäre Datei
    private static byte[] Convert(dynamic image, int quality, int? maxWidth)
    {
        dynamic process = Create("WIA.ImageProcess");
        if (maxWidth is int w)
        {
            process.Filters.Add(FilterId(process, "Scale"));
            Set(Last(process.Filters).Properties, "MaximumWidth", w);
            Set(Last(process.Filters).Properties, "MaximumHeight", w * 2);
        }
        process.Filters.Add(FilterId(process, "Convert"));
        Set(Last(process.Filters).Properties, "FormatID", FormatJpeg);
        Set(Last(process.Filters).Properties, "Quality", quality);
        dynamic result = process.Apply(image);

        string file = Path.Combine(Path.GetTempPath(), $"stykker-scan-{Guid.NewGuid():N}.jpg");
        try
        {
            result.SaveFile(file);
            return File.ReadAllBytes(file);
        }
        finally
        {
            try { File.Delete(file); } catch (IOException) { }
        }
    }

    private static string FilterId(dynamic process, string name)
    {
        foreach (dynamic info in process.FilterInfos)
            if ((string)info.Name == name) return (string)info.FilterID;
        throw new ScanException($"Windows lacks the image filter \"{name}\".");
    }

    private static dynamic Last(dynamic collection)
    {
        dynamic? last = null;
        foreach (dynamic x in collection) last = x;
        return last!;
    }

    private static object? Property(dynamic properties, string name)
    {
        foreach (dynamic p in properties)
            if ((string)p.Name == name) return p.Value;
        return null;
    }

    private static void Set(dynamic properties, string name, object value)
    {
        foreach (dynamic p in properties)
            if ((string)p.Name == name) { p.Value = value; return; }
    }

    // Eine Eigenschaft nach Nummer; ein Gerät, das sie nicht kennt oder den Wert nicht annimmt, behält seinen eigenen
    private static void Set(dynamic properties, int id, int value)
    {
        foreach (dynamic p in properties)
            if ((int)p.PropertyID == id)
            {
                try { p.Value = value; } catch (COMException) { }
                return;
            }
    }

    private static void SetToMax(dynamic properties, int id)
    {
        foreach (dynamic p in properties)
            if ((int)p.PropertyID == id)
            {
                try { p.Value = (int)p.SubTypeMax; } catch (COMException) { } catch (Microsoft.CSharp.RuntimeBinder.RuntimeBinderException) { }
                return;
            }
    }

    private static dynamic Create(string progId) =>
        Activator.CreateInstance(Type.GetTypeFromProgID(progId) ?? throw new ScanException("Windows Image Acquisition (WIA) is missing."))!;

    // Die WIA-Fehler, die man am Scanner beheben kann, als Text
    private static dynamic Wia(Func<dynamic> call)
    {
        try { return call(); }
        catch (COMException ex)
        {
            throw new ScanException((uint)ex.HResult switch
            {
                0x80210006 => "The scanner is busy. Try again in a moment.",
                0x80210005 => "The scanner is off or not connected.",
                0x8021000A => "The scanner is warming up. Try again in a moment.",
                0x80210064 => "The scan was cancelled.",
                0x80210002 => "The scanner reports a paper jam.",
                0x8021000C => "The scanner's lid is open or it needs attention.",
                _ => $"The scanner did not scan ({ex.Message.Trim()}).",
            }, ex);
        }
    }

    private static T OnSta<T>(Func<T> work)
    {
        T result = default!;
        Exception? error = null;
        var thread = new Thread(() =>
        {
            try { result = work(); }
            catch (Exception ex) { error = ex; }
        }) { IsBackground = true, Name = "WIA scan" };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();
        if (error != null) ExceptionDispatchInfo.Capture(error).Throw();
        return result;
    }
}

// Ein Fehler, dessen Text die Seite zeigen kann
public sealed class ScanException(string message, Exception? inner = null) : Exception(message, inner);
