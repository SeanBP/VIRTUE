#if UNITY_EDITOR_OSX || (!UNITY_EDITOR && UNITY_STANDALONE_OSX)
using System;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading;

namespace VirtueCore.Recording
{
    // H.264 MP4 through macOS' AVFoundation (AVAssetWriter), reached through
    // the Objective-C runtime, so it needs no native plugin.
    public sealed class AVFoundationSink : IFrameSink
    {
        public string OutputPath { get; }

        private readonly int width, height, fps;
        private readonly byte[] bgra;
        private IntPtr writer, input, adaptor;
        private long frameIndex;

        private const string Objc = "/usr/lib/libobjc.A.dylib";
        private const string LibSystem = "/usr/lib/libSystem.B.dylib";
        private const string CoreVideo = "/System/Library/Frameworks/CoreVideo.framework/CoreVideo";
        private const string AVFoundationPath = "/System/Library/Frameworks/AVFoundation.framework/AVFoundation";
        private const uint kCVPixelFormatType_32BGRA = 0x42475241;   // 'BGRA'
        private const long AVAssetWriterStatusWriting = 1, AVAssetWriterStatusCompleted = 2;

        public AVFoundationSink(string path, int width, int height, int fps)
        {
            OutputPath = path;
            this.width = width;
            this.height = height;
            this.fps = fps;
            bgra = new byte[width * height * 4];

            IntPtr av = dlopen(AVFoundationPath, RTLD_NOW);
            IntPtr cv = dlopen(CoreVideo, RTLD_NOW);
            if (av == IntPtr.Zero || cv == IntPtr.Zero)
                throw new IOException("AVFoundation isn't available");

            IntPtr pool = objc_autoreleasePoolPush();
            try
            {
                if (File.Exists(path)) File.Delete(path);

                IntPtr url = Send(Class("NSURL"), Sel("fileURLWithPath:"), NSString(path));
                IntPtr error = IntPtr.Zero;
                writer = SendInitWriter(Send(Class("AVAssetWriter"), Sel("alloc")),
                                        Sel("initWithURL:fileType:error:"), url, Constant(av, "AVFileTypeMPEG4"), ref error);
                if (writer == IntPtr.Zero)
                    throw new IOException("AVAssetWriter: " + Describe(error));

                IntPtr compression = Dictionary(
                    new[] { Constant(av, "AVVideoAverageBitRateKey") },
                    new[] { Number(Math.Min(60_000_000L, (long)width * height * fps / 5)) });
                IntPtr settings = Dictionary(
                    new[] { Constant(av, "AVVideoCodecKey"), Constant(av, "AVVideoWidthKey"),
                            Constant(av, "AVVideoHeightKey"), Constant(av, "AVVideoCompressionPropertiesKey") },
                    new[] { Constant(av, "AVVideoCodecTypeH264"), Number(width), Number(height), compression });

                input = Send(Class("AVAssetWriterInput"), Sel("assetWriterInputWithMediaType:outputSettings:"),
                             Constant(av, "AVMediaTypeVideo"), settings);
                if (input == IntPtr.Zero) throw new IOException("AVAssetWriterInput couldn't be made");
                Send(input, Sel("retain"));
                SendBool(input, Sel("setExpectsMediaDataInRealTime:"), false);
                if (!SendReturnsBool(writer, Sel("canAddInput:"), input))
                    throw new IOException("AVAssetWriter can't take an H.264 input");
                Send(writer, Sel("addInput:"), input);

                IntPtr bufferAttributes = Dictionary(
                    new[] { Constant(cv, "kCVPixelBufferPixelFormatTypeKey"), Constant(cv, "kCVPixelBufferWidthKey"),
                            Constant(cv, "kCVPixelBufferHeightKey") },
                    new[] { Number(kCVPixelFormatType_32BGRA), Number(width), Number(height) });
                adaptor = Send(Class("AVAssetWriterInputPixelBufferAdaptor"),
                               Sel("assetWriterInputPixelBufferAdaptorWithAssetWriterInput:sourcePixelBufferAttributes:"),
                               input, bufferAttributes);
                if (adaptor == IntPtr.Zero) throw new IOException("pixel buffer adaptor couldn't be made");
                Send(adaptor, Sel("retain"));

                if (!SendReturnsBool(writer, Sel("startWriting")))
                    throw new IOException("AVAssetWriter couldn't start: " + Describe(Send(writer, Sel("error"))));
                SendTime(writer, Sel("startSessionAtSourceTime:"), new CMTime(0, fps));
            }
            catch
            {
                ReleaseAll();
                throw;
            }
            finally
            {
                objc_autoreleasePoolPop(pool);
            }
        }

        public void Write(byte[] rgba)
        {
            FrameSinks.ToBgraTopDown(rgba, bgra, width, height);

            IntPtr pool = objc_autoreleasePoolPush();
            try
            {
                WaitUntilReady();

                IntPtr buffer = IntPtr.Zero;
                IntPtr bufferPool = Send(adaptor, Sel("pixelBufferPool"));
                int status = bufferPool != IntPtr.Zero
                    ? CVPixelBufferPoolCreatePixelBuffer(IntPtr.Zero, bufferPool, out buffer)
                    : CVPixelBufferCreate(IntPtr.Zero, (IntPtr)width, (IntPtr)height, kCVPixelFormatType_32BGRA, IntPtr.Zero, out buffer);
                if (status != 0 || buffer == IntPtr.Zero)
                    throw new IOException("couldn't make a pixel buffer (" + status + ")");
                try
                {
                    CVPixelBufferLockBaseAddress(buffer, 0);
                    IntPtr baseAddress = CVPixelBufferGetBaseAddress(buffer);
                    int rowBytes = (int)CVPixelBufferGetBytesPerRow(buffer);
                    int row = width * 4;
                    for (int y = 0; y < height; y++)
                        Marshal.Copy(bgra, y * row, baseAddress + y * rowBytes, row);
                    CVPixelBufferUnlockBaseAddress(buffer, 0);

                    if (!SendAppend(adaptor, Sel("appendPixelBuffer:withPresentationTime:"), buffer, new CMTime(frameIndex, fps)))
                        throw new IOException("couldn't add a frame: " + Describe(Send(writer, Sel("error"))));
                    frameIndex++;
                }
                finally
                {
                    CVPixelBufferRelease(buffer);
                }
            }
            finally
            {
                objc_autoreleasePoolPop(pool);
            }
        }

        private void WaitUntilReady()
        {
            for (int i = 0; i < 5000 && !SendReturnsBool(input, Sel("isReadyForMoreMediaData")); i++)
                Thread.Sleep(1);
        }

        public void Finish()
        {
            IntPtr pool = objc_autoreleasePoolPush();
            try
            {
                Send(input, Sel("markAsFinished"));
                // finishWritingWithCompletionHandler: wants a block; an empty
                // global block will do, and the writer's status says when
                // it's done.
                Send(writer, Sel("finishWritingWithCompletionHandler:"), EmptyBlock());
                long waited = 0;
                long status;
                while ((status = SendReturnsLong(writer, Sel("status"))) == AVAssetWriterStatusWriting && waited < 120000)
                {
                    Thread.Sleep(10);
                    waited += 10;
                }
                if (status != AVAssetWriterStatusCompleted)
                    throw new IOException("the video couldn't be finished: " + Describe(Send(writer, Sel("error"))));
            }
            finally
            {
                objc_autoreleasePoolPop(pool);
                ReleaseAll();
            }
        }

        public void Abort()
        {
            try { if (writer != IntPtr.Zero) Send(writer, Sel("cancelWriting")); } catch { }
            ReleaseAll();
            try { File.Delete(OutputPath); } catch { }
        }

        private void ReleaseAll()
        {
            if (adaptor != IntPtr.Zero) { Send(adaptor, Sel("release")); adaptor = IntPtr.Zero; }
            if (input != IntPtr.Zero) { Send(input, Sel("release")); input = IntPtr.Zero; }
            if (writer != IntPtr.Zero) { Send(writer, Sel("release")); writer = IntPtr.Zero; }
        }

        // ---- Objective-C helpers ----

        private static IntPtr Class(string name)
        {
            IntPtr c = objc_getClass(name);
            if (c == IntPtr.Zero) throw new IOException("class " + name + " not found");
            return c;
        }

        private static IntPtr Sel(string name) => sel_registerName(name);

        private static IntPtr NSString(string s) =>
            Send(Class("NSString"), Sel("stringWithUTF8String:"), Utf8(s));

        private static IntPtr Utf8(string s)
        {
            // Leaked deliberately: a handful of short strings per video.
            byte[] bytes = System.Text.Encoding.UTF8.GetBytes(s + "\0");
            IntPtr p = Marshal.AllocHGlobal(bytes.Length);
            Marshal.Copy(bytes, 0, p, bytes.Length);
            return p;
        }

        private static IntPtr Number(long value) =>
            SendLong(Class("NSNumber"), Sel("numberWithLongLong:"), value);

        private static IntPtr Dictionary(IntPtr[] keys, IntPtr[] values) =>
            SendDictionary(Class("NSDictionary"), Sel("dictionaryWithObjects:forKeys:count:"), values, keys, (IntPtr)keys.Length);

        // The value of an exported NSString/CFString constant.
        private static IntPtr Constant(IntPtr library, string name)
        {
            IntPtr symbol = dlsym(library, name);
            if (symbol == IntPtr.Zero) throw new IOException(name + " not found");
            return Marshal.ReadIntPtr(symbol);
        }

        private static string Describe(IntPtr nsError)
        {
            if (nsError == IntPtr.Zero) return "unknown error";
            IntPtr text = Send(nsError, Sel("localizedDescription"));
            IntPtr utf8 = text != IntPtr.Zero ? Send(text, Sel("UTF8String")) : IntPtr.Zero;
            return utf8 != IntPtr.Zero ? Marshal.PtrToStringAnsi(utf8) : "unknown error";
        }

        // A global block that does nothing: { isa, flags, reserved, invoke, descriptor }.
        private static IntPtr emptyBlock;
        private delegate void BlockInvoke(IntPtr block);
        private static readonly BlockInvoke noOp = _ => { };

        private static IntPtr EmptyBlock()
        {
            if (emptyBlock != IntPtr.Zero) return emptyBlock;
            IntPtr descriptor = Marshal.AllocHGlobal(IntPtr.Size * 2);
            Marshal.WriteIntPtr(descriptor, 0, IntPtr.Zero);
            Marshal.WriteIntPtr(descriptor, IntPtr.Size, (IntPtr)(IntPtr.Size * 3 + 8));   // the block's size
            IntPtr block = Marshal.AllocHGlobal(IntPtr.Size * 3 + 8);
            Marshal.WriteIntPtr(block, 0, dlsym(dlopen(LibSystem, RTLD_NOW), "_NSConcreteGlobalBlock"));
            Marshal.WriteInt32(block, IntPtr.Size, 1 << 28);   // BLOCK_IS_GLOBAL
            Marshal.WriteInt32(block, IntPtr.Size + 4, 0);
            Marshal.WriteIntPtr(block, IntPtr.Size + 8, Marshal.GetFunctionPointerForDelegate(noOp));
            Marshal.WriteIntPtr(block, IntPtr.Size * 2 + 8, descriptor);
            emptyBlock = block;
            return block;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct CMTime
        {
            public long value;
            public int timescale;
            public uint flags;
            public long epoch;
            public CMTime(long value, int timescale) { this.value = value; this.timescale = timescale; flags = 1; epoch = 0; }
        }

        private const int RTLD_NOW = 2;
        [DllImport(LibSystem)] private static extern IntPtr dlopen(string path, int mode);
        [DllImport(LibSystem)] private static extern IntPtr dlsym(IntPtr handle, string name);

        [DllImport(Objc)] private static extern IntPtr objc_getClass(string name);
        [DllImport(Objc)] private static extern IntPtr sel_registerName(string name);
        [DllImport(Objc)] private static extern IntPtr objc_autoreleasePoolPush();
        [DllImport(Objc)] private static extern void objc_autoreleasePoolPop(IntPtr pool);

        [DllImport(Objc, EntryPoint = "objc_msgSend")] private static extern IntPtr Send(IntPtr receiver, IntPtr selector);
        [DllImport(Objc, EntryPoint = "objc_msgSend")] private static extern IntPtr Send(IntPtr receiver, IntPtr selector, IntPtr a);
        [DllImport(Objc, EntryPoint = "objc_msgSend")] private static extern IntPtr Send(IntPtr receiver, IntPtr selector, IntPtr a, IntPtr b);
        [DllImport(Objc, EntryPoint = "objc_msgSend")] private static extern IntPtr SendLong(IntPtr receiver, IntPtr selector, long a);
        [DllImport(Objc, EntryPoint = "objc_msgSend")] private static extern long SendReturnsLong(IntPtr receiver, IntPtr selector);
        [DllImport(Objc, EntryPoint = "objc_msgSend")] private static extern void SendBool(IntPtr receiver, IntPtr selector, [MarshalAs(UnmanagedType.I1)] bool a);
        [DllImport(Objc, EntryPoint = "objc_msgSend")] [return: MarshalAs(UnmanagedType.I1)] private static extern bool SendReturnsBool(IntPtr receiver, IntPtr selector);
        [DllImport(Objc, EntryPoint = "objc_msgSend")] [return: MarshalAs(UnmanagedType.I1)] private static extern bool SendReturnsBool(IntPtr receiver, IntPtr selector, IntPtr a);
        [DllImport(Objc, EntryPoint = "objc_msgSend")] private static extern IntPtr SendInitWriter(IntPtr receiver, IntPtr selector, IntPtr url, IntPtr fileType, ref IntPtr error);
        [DllImport(Objc, EntryPoint = "objc_msgSend")] private static extern IntPtr SendDictionary(IntPtr receiver, IntPtr selector, IntPtr[] objects, IntPtr[] keys, IntPtr count);
        [DllImport(Objc, EntryPoint = "objc_msgSend")] private static extern void SendTime(IntPtr receiver, IntPtr selector, CMTime time);
        [DllImport(Objc, EntryPoint = "objc_msgSend")] [return: MarshalAs(UnmanagedType.I1)] private static extern bool SendAppend(IntPtr receiver, IntPtr selector, IntPtr pixelBuffer, CMTime time);

        [DllImport(CoreVideo)] private static extern int CVPixelBufferCreate(IntPtr allocator, IntPtr width, IntPtr height, uint format, IntPtr attributes, out IntPtr buffer);
        [DllImport(CoreVideo)] private static extern int CVPixelBufferPoolCreatePixelBuffer(IntPtr allocator, IntPtr pool, out IntPtr buffer);
        [DllImport(CoreVideo)] private static extern int CVPixelBufferLockBaseAddress(IntPtr buffer, ulong flags);
        [DllImport(CoreVideo)] private static extern int CVPixelBufferUnlockBaseAddress(IntPtr buffer, ulong flags);
        [DllImport(CoreVideo)] private static extern IntPtr CVPixelBufferGetBaseAddress(IntPtr buffer);
        [DllImport(CoreVideo)] private static extern IntPtr CVPixelBufferGetBytesPerRow(IntPtr buffer);
        [DllImport(CoreVideo)] private static extern void CVPixelBufferRelease(IntPtr buffer);
    }
}
#endif
