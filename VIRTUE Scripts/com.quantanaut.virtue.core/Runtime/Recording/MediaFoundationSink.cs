#if UNITY_EDITOR_WIN || (!UNITY_EDITOR && UNITY_STANDALONE_WIN)
using System;
using System.IO;
using System.Runtime.InteropServices;

namespace VirtueCore.Recording
{
    // H.264 MP4 through Windows' Media Foundation sink writer (part of
    // Windows since 7; the H.264 encoder is included in every edition
    // except the "N" ones without the Media Feature Pack).
    //
    // The COM interfaces are called through their vtables directly, so this
    // needs no native plugin and works with both Mono and IL2CPP.
    public sealed class MediaFoundationSink : IFrameSink
    {
        public string OutputPath { get; }

        private readonly int width, height, fps;
        private readonly int frameBytes;
        private IntPtr writer;
        private uint stream;
        private long frameIndex;
        private bool started;
        private readonly byte[] bgra;

        public MediaFoundationSink(string path, int width, int height, int fps)
        {
            OutputPath = path;
            this.width = width;
            this.height = height;
            this.fps = fps;
            frameBytes = width * height * 4;
            bgra = new byte[frameBytes];

            CoInitializeEx(IntPtr.Zero, 0);   // already initialised on Unity's thread is fine
            Check(MFStartup(MF_VERSION, 0), "MFStartup");
            started = true;

            IntPtr attributes = IntPtr.Zero, output = IntPtr.Zero, input = IntPtr.Zero;
            try
            {
                Check(MFCreateAttributes(out attributes, 1), "MFCreateAttributes");
                Guid hw = MF_READWRITE_ENABLE_HARDWARE_TRANSFORMS;
                Check(V<SetUINT32>(attributes, 21)(attributes, ref hw, 1), "hardware transforms");

                if (File.Exists(path)) File.Delete(path);
                Check(MFCreateSinkWriterFromURL(path, IntPtr.Zero, attributes, out writer), "MFCreateSinkWriterFromURL");

                ulong size = ((ulong)(uint)width << 32) | (uint)height;
                ulong rate = ((ulong)(uint)fps << 32) | 1u;
                ulong aspect = (1ul << 32) | 1u;

                Check(MFCreateMediaType(out output), "MFCreateMediaType");
                SetGuidAttr(output, MF_MT_MAJOR_TYPE, MFMediaType_Video);
                SetGuidAttr(output, MF_MT_SUBTYPE, MFVideoFormat_H264);
                SetUint32Attr(output, MF_MT_AVG_BITRATE, (uint)Math.Min(60_000_000L, (long)width * height * fps / 5));
                SetUint32Attr(output, MF_MT_INTERLACE_MODE, 2);   // progressive
                SetUint64Attr(output, MF_MT_FRAME_SIZE, size);
                SetUint64Attr(output, MF_MT_FRAME_RATE, rate);
                SetUint64Attr(output, MF_MT_PIXEL_ASPECT_RATIO, aspect);
                Check(V<AddStream>(writer, 3)(writer, output, out stream), "AddStream");

                Check(MFCreateMediaType(out input), "MFCreateMediaType");
                SetGuidAttr(input, MF_MT_MAJOR_TYPE, MFMediaType_Video);
                SetGuidAttr(input, MF_MT_SUBTYPE, MFVideoFormat_RGB32);
                SetUint32Attr(input, MF_MT_INTERLACE_MODE, 2);
                SetUint32Attr(input, MF_MT_DEFAULT_STRIDE, (uint)(width * 4));   // top row first
                SetUint64Attr(input, MF_MT_FRAME_SIZE, size);
                SetUint64Attr(input, MF_MT_FRAME_RATE, rate);
                SetUint64Attr(input, MF_MT_PIXEL_ASPECT_RATIO, aspect);
                Check(V<SetInputMediaType>(writer, 4)(writer, stream, input, IntPtr.Zero), "SetInputMediaType");

                Check(V<NoArgs>(writer, 5)(writer), "BeginWriting");
            }
            catch
            {
                Release(ref writer);
                Shutdown();
                throw;
            }
            finally
            {
                Release(ref attributes);
                Release(ref output);
                Release(ref input);
            }
        }

        public void Write(byte[] rgba)
        {
            FrameSinks.ToBgraTopDown(rgba, bgra, width, height);

            IntPtr buffer = IntPtr.Zero, sample = IntPtr.Zero;
            try
            {
                Check(MFCreateMemoryBuffer((uint)frameBytes, out buffer), "MFCreateMemoryBuffer");
                Check(V<Lock>(buffer, 3)(buffer, out IntPtr data, out _, out _), "Lock");
                Marshal.Copy(bgra, 0, data, frameBytes);
                V<NoArgs>(buffer, 4)(buffer);   // Unlock
                Check(V<SetUInt>(buffer, 6)(buffer, (uint)frameBytes), "SetCurrentLength");

                Check(MFCreateSample(out sample), "MFCreateSample");
                Check(V<AddBuffer>(sample, 42)(sample, buffer), "AddBuffer");
                long start = frameIndex * 10_000_000L / fps;
                long end = (frameIndex + 1) * 10_000_000L / fps;
                Check(V<SetLong>(sample, 36)(sample, start), "SetSampleTime");
                Check(V<SetLong>(sample, 38)(sample, end - start), "SetSampleDuration");
                Check(V<WriteSample>(writer, 6)(writer, stream, sample), "WriteSample");
                frameIndex++;
            }
            finally
            {
                Release(ref sample);
                Release(ref buffer);
            }
        }

        public void Finish()
        {
            try
            {
                Check(V<NoArgs>(writer, 11)(writer), "Finalize");
            }
            finally
            {
                Release(ref writer);
                Shutdown();
            }
        }

        public void Abort()
        {
            Release(ref writer);
            Shutdown();
            try { File.Delete(OutputPath); } catch { }
        }

        private void Shutdown()
        {
            if (started) { MFShutdown(); started = false; }
        }

        // ---- COM plumbing ----

        private static T V<T>(IntPtr obj, int slot) where T : Delegate
        {
            IntPtr vtable = Marshal.ReadIntPtr(obj);
            IntPtr fn = Marshal.ReadIntPtr(vtable, slot * IntPtr.Size);
            return Marshal.GetDelegateForFunctionPointer<T>(fn);
        }

        private static void Release(ref IntPtr obj)
        {
            if (obj == IntPtr.Zero) return;
            V<ReleaseFn>(obj, 2)(obj);
            obj = IntPtr.Zero;
        }

        private static void Check(int hr, string what)
        {
            if (hr < 0) throw new IOException(what + " failed (0x" + hr.ToString("X8") + ")");
        }

        // IMFAttributes: SetUINT32 = slot 21, SetUINT64 = 22, SetGUID = 24.
        private static void SetGuidAttr(IntPtr obj, Guid key, Guid value) =>
            Check(V<SetGUID>(obj, 24)(obj, ref key, ref value), "SetGUID");
        private static void SetUint32Attr(IntPtr obj, Guid key, uint value) =>
            Check(V<SetUINT32>(obj, 21)(obj, ref key, value), "SetUINT32");
        private static void SetUint64Attr(IntPtr obj, Guid key, ulong value) =>
            Check(V<SetUINT64>(obj, 22)(obj, ref key, value), "SetUINT64");

        [UnmanagedFunctionPointer(CallingConvention.StdCall)] private delegate uint ReleaseFn(IntPtr self);
        [UnmanagedFunctionPointer(CallingConvention.StdCall)] private delegate int NoArgs(IntPtr self);
        [UnmanagedFunctionPointer(CallingConvention.StdCall)] private delegate int SetUINT32(IntPtr self, ref Guid key, uint value);
        [UnmanagedFunctionPointer(CallingConvention.StdCall)] private delegate int SetUINT64(IntPtr self, ref Guid key, ulong value);
        [UnmanagedFunctionPointer(CallingConvention.StdCall)] private delegate int SetGUID(IntPtr self, ref Guid key, ref Guid value);
        [UnmanagedFunctionPointer(CallingConvention.StdCall)] private delegate int AddStream(IntPtr self, IntPtr mediaType, out uint stream);
        [UnmanagedFunctionPointer(CallingConvention.StdCall)] private delegate int SetInputMediaType(IntPtr self, uint stream, IntPtr mediaType, IntPtr encodingParameters);
        [UnmanagedFunctionPointer(CallingConvention.StdCall)] private delegate int WriteSample(IntPtr self, uint stream, IntPtr sample);
        [UnmanagedFunctionPointer(CallingConvention.StdCall)] private delegate int Lock(IntPtr self, out IntPtr data, out uint maxLength, out uint currentLength);
        [UnmanagedFunctionPointer(CallingConvention.StdCall)] private delegate int SetUInt(IntPtr self, uint value);
        [UnmanagedFunctionPointer(CallingConvention.StdCall)] private delegate int SetLong(IntPtr self, long value);
        [UnmanagedFunctionPointer(CallingConvention.StdCall)] private delegate int AddBuffer(IntPtr self, IntPtr buffer);

        private const uint MF_VERSION = 0x00020070;

        [DllImport("ole32.dll")] private static extern int CoInitializeEx(IntPtr reserved, uint coInit);
        [DllImport("mfplat.dll")] private static extern int MFStartup(uint version, uint flags);
        [DllImport("mfplat.dll")] private static extern int MFShutdown();
        [DllImport("mfplat.dll")] private static extern int MFCreateAttributes(out IntPtr attributes, uint initialSize);
        [DllImport("mfplat.dll")] private static extern int MFCreateMediaType(out IntPtr mediaType);
        [DllImport("mfplat.dll")] private static extern int MFCreateSample(out IntPtr sample);
        [DllImport("mfplat.dll")] private static extern int MFCreateMemoryBuffer(uint maxLength, out IntPtr buffer);
        [DllImport("mfreadwrite.dll", CharSet = CharSet.Unicode)]
        private static extern int MFCreateSinkWriterFromURL(string url, IntPtr byteStream, IntPtr attributes, out IntPtr sinkWriter);

        private static readonly Guid MF_READWRITE_ENABLE_HARDWARE_TRANSFORMS = new Guid("a634a91c-822b-41b9-a494-4de4643612b0");
        private static readonly Guid MF_MT_MAJOR_TYPE = new Guid("48eba18e-f8c9-4687-bf11-0a74c9f96a8f");
        private static readonly Guid MF_MT_SUBTYPE = new Guid("f7e34c9a-42e8-4714-b74b-cb29d72c35e5");
        private static readonly Guid MF_MT_AVG_BITRATE = new Guid("20332624-fb0d-4d9e-bd0d-cbf6786c102e");
        private static readonly Guid MF_MT_INTERLACE_MODE = new Guid("e2724bb8-e676-4806-b4b2-a8d6efb44ccd");
        private static readonly Guid MF_MT_FRAME_SIZE = new Guid("1652c33d-d6b2-4012-b834-72030849a37d");
        private static readonly Guid MF_MT_FRAME_RATE = new Guid("c459a2e8-3d2c-4e44-b132-fee5156c7bb0");
        private static readonly Guid MF_MT_PIXEL_ASPECT_RATIO = new Guid("c6376a1e-8d0a-4027-be45-6d9a0ad39bb6");
        private static readonly Guid MF_MT_DEFAULT_STRIDE = new Guid("644b4e48-1e02-4516-b0eb-c01ca9d49ac6");
        private static readonly Guid MFMediaType_Video = new Guid("73646976-0000-0010-8000-00aa00389b71");
        private static readonly Guid MFVideoFormat_H264 = new Guid("34363248-0000-0010-8000-00aa00389b71");
        private static readonly Guid MFVideoFormat_RGB32 = new Guid("00000016-0000-0010-8000-00aa00389b71");
    }
}
#endif
