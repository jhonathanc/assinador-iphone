// SPDX-License-Identifier: AGPL-3.0-only
using System.Buffers;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using Assinador.Core.Pdf;
using Foundation;
using Microsoft.Maui.ApplicationModel;
using UIKit;
using UniformTypeIdentifiers;

namespace Assinador.iOS.Services;

public sealed class NativeDocuments
{
    private NSUrl? pendingOpen;
    public event Action? OpenRequested;

    public void ReceiveOpenUrl(NSUrl url)
    {
        pendingOpen?.Dispose();
        pendingOpen = url;
        OpenRequested?.Invoke();
    }

    public NSUrl? TakeOpenUrl()
    {
        var url = pendingOpen;
        pendingOpen = null;
        return url;
    }

    public Task<NSUrl?> PickPdfAsync() => PickAsync([UTTypes.Pdf]);

    public Task<NSUrl?> PickFolderAsync() => PickAsync([UTTypes.Folder]);

    public Task<NSUrl?> PickCertificateAsync()
    {
        // Document providers sometimes classify PKCS#12 as generic data. Validate the extension again on read.
        return PickAsync([UTTypes.Pkcs12, UTTypes.Data]);
    }

    private static async Task<NSUrl?> PickAsync(UTType[] types)
    {
        var presenter = Platform.GetCurrentUIViewController()
            ?? throw new InvalidDataException("Não foi possível abrir o seletor do iOS.");
        using var picker = new UIDocumentPickerViewController(types, asCopy: false) { AllowsMultipleSelection = false };
        var completion = new TaskCompletionSource<NSUrl?>(TaskCreationOptions.RunContinuationsAsynchronously);
        using var callback = new PickerDelegate(completion);
        picker.Delegate = callback;
        picker.ModalPresentationStyle = UIModalPresentationStyle.FullScreen;
        presenter.PresentViewController(picker, true, null);
        return await completion.Task;
    }

    private sealed class PickerDelegate(TaskCompletionSource<NSUrl?> completion) : UIDocumentPickerDelegate
    {
        public override void DidPickDocument(UIDocumentPickerViewController controller, NSUrl[] urls) =>
            completion.TrySetResult(urls.Length == 1 ? urls[0] : null);

        public override void WasCancelled(UIDocumentPickerViewController controller) => completion.TrySetResult(null);
    }

    public static string CreateSession()
    {
        var directory = Path.Combine(Path.GetTempPath(), $"assinador-pdf-{Guid.NewGuid():N}");
        Directory.CreateDirectory(directory);
        using var url = NSUrl.FromFilename(directory);
        using var excluded = NSNumber.FromBoolean(true);
        _ = url.SetResource(NSUrl.IsExcludedFromBackupKey, excluded);
        return directory;
    }

    public static void CleanOldSessions()
    {
        foreach (var directory in Directory.EnumerateDirectories(Path.GetTempPath(), "assinador-pdf-*"))
        {
            var suffix = Path.GetFileName(directory)["assinador-pdf-".Length..];
            if (!Guid.TryParseExact(suffix, "N", out _))
                continue;
            try { Directory.Delete(directory, recursive: true); }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }
    }

    public static void CopyPdf(NSUrl url, string target, CancellationToken token) =>
        Read(url, path =>
        {
            using var input = File.OpenRead(path);
            if (input.Length > PadesSigner.MaximumPdfBytes)
                throw new InvalidDataException("O PDF excede o limite de 40 MB.");
            using var output = new FileStream(target, FileMode.CreateNew, FileAccess.Write, FileShare.None);
            Copy(input, output, PadesSigner.MaximumPdfBytes, token);
            return true;
        });

    public static byte[] ReadCertificate(NSUrl url, CancellationToken token)
    {
        var suffix = Path.GetExtension(url.Path)?.ToLowerInvariant();
        if (suffix is not (".p12" or ".pfx" or ".pkcs12"))
            throw new InvalidDataException("Selecione um arquivo .pfx, .p12 ou .pkcs12.");

        return Read(url, path =>
        {
            using var input = File.OpenRead(path);
            if (input.Length is <= 0 or > AppleCertificateStore.MaximumImportBytes)
                throw new InvalidDataException("O arquivo PKCS#12 está vazio ou excede 8 MB.");
            token.ThrowIfCancellationRequested();
            var data = new byte[(int)input.Length];
            try
            {
                input.ReadExactly(data);
                if (input.ReadByte() != -1)
                    throw new InvalidDataException("O arquivo foi alterado durante a leitura.");
                token.ThrowIfCancellationRequested();
                return data;
            }
            catch
            {
                CryptographicOperations.ZeroMemory(data);
                throw;
            }
        });
    }

    public static string Export(NSUrl folder, string source, string originalName, CancellationToken token)
    {
        if (!folder.StartAccessingSecurityScopedResource())
            throw new InvalidDataException("O provedor não concedeu acesso à pasta escolhida.");
        try
        {
            using var coordination = new NSFileCoordinator();
            string? result = null;
            Exception? failure = null;
            coordination.CoordinateWrite(folder, NSFileCoordinatorWritingOptions.ForMerging, out var error, url =>
            {
                try { result = Publish(url.Path!, source, originalName, token); }
                catch (Exception ex) { failure = ex; }
            });
            using (error)
            {
                if (result is not null)
                    return result;
                if (failure is OperationCanceledException canceled)
                    throw canceled;
                if (failure is InvalidDataException invalid)
                    throw invalid;
                throw new InvalidDataException("Não foi possível salvar nesta pasta. Escolha uma pasta gravável no app Arquivos.");
            }
        }
        finally
        {
            folder.StopAccessingSecurityScopedResource();
        }
    }

    private static string Publish(string folder, string source, string originalName, CancellationToken token)
    {
        var stem = Path.GetFileNameWithoutExtension(originalName);
        stem = new string(stem.Where(c => !char.IsControl(c) && c is not ('/' or ':' or '\\')).Take(60).ToArray()).Trim();
        if (string.IsNullOrWhiteSpace(stem))
            stem = "documento";
        var staging = Path.Combine(folder, $".assinador-{Guid.NewGuid():N}.tmp");
        var owned = false;
        try
        {
            token.ThrowIfCancellationRequested();
            using (var input = File.OpenRead(source))
            using (var output = new FileStream(staging, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                owned = true;
                Copy(input, output, long.MaxValue, token);
                output.Flush(flushToDisk: true);
            }

            for (var counter = 1; counter <= 100; counter++)
            {
                token.ThrowIfCancellationRequested();
                var name = counter == 1 ? $"{stem}_assinado.pdf" : $"{stem}_assinado_{counter}.pdf";
                // Atomic Darwin rename with RENAME_EXCL. No existing destination can be replaced.
                if (RenameExclusive(staging, Path.Combine(folder, name), 0x00000004) == 0)
                {
                    owned = false;
                    return name;
                }
                if (Marshal.GetLastPInvokeError() != 17) // EEXIST
                    throw new IOException("O provedor não aceita gravação exclusiva.");
            }
            throw new InvalidDataException("Há muitas cópias com o mesmo nome na pasta escolhida.");
        }
        finally
        {
            if (owned)
                File.Delete(staging);
        }
    }

    private static T Read<T>(NSUrl url, Func<string, T> access)
    {
        var scoped = url.StartAccessingSecurityScopedResource();
        try
        {
            using var coordinator = new NSFileCoordinator();
            var completed = false;
            T? result = default;
            Exception? failure = null;
            coordinator.CoordinateRead(url, NSFileCoordinatorReadingOptions.WithoutChanges, out var error, coordinated =>
            {
                try
                {
                    result = access(coordinated.Path!);
                    completed = true;
                }
                catch (Exception ex) { failure = ex; }
            });
            using (error)
            {
                if (completed)
                    return result!;
                if (failure is OperationCanceledException canceled)
                    throw canceled;
                if (failure is InvalidDataException invalid)
                    throw invalid;
                throw new InvalidDataException("Não foi possível ler o arquivo selecionado.");
            }
        }
        finally
        {
            if (scoped)
                url.StopAccessingSecurityScopedResource();
        }
    }

    private static void Copy(Stream input, Stream output, long limit, CancellationToken token)
    {
        var buffer = ArrayPool<byte>.Shared.Rent(65536);
        try
        {
            long size = 0;
            int count;
            while ((count = input.Read(buffer)) != 0)
            {
                token.ThrowIfCancellationRequested();
                size += count;
                if (size > limit)
                    throw new InvalidDataException("O PDF excede o limite de 40 MB.");
                output.Write(buffer, 0, count);
            }
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(buffer, clearArray: true);
        }
    }

    [DllImport("__Internal", EntryPoint = "renamex_np", SetLastError = true)]
    private static extern int RenameExclusive(
        [MarshalAs(UnmanagedType.LPUTF8Str)] string source, [MarshalAs(UnmanagedType.LPUTF8Str)] string target, uint flags);
}
