using System;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;

namespace SkrinshoterApp;

public class ProgressableStreamContent : HttpContent
{
	private readonly CancellationToken cancellationToken;

	private Stream content;

	private int bufferSize;

	private bool contentConsumed;

	private IProgress<long> progressHandler;

	public ProgressableStreamContent(Stream content, IProgress<long> progressHandler, int bufferSize = 4096, CancellationToken cancellationToken = default)
	{
		if (content == null)
		{
			throw new ArgumentNullException("content");
		}
		if (bufferSize <= 0)
		{
			throw new ArgumentOutOfRangeException("bufferSize");
		}
		this.cancellationToken = cancellationToken;
		this.content = content;
		this.bufferSize = bufferSize;
		this.progressHandler = progressHandler;
		Headers.ContentLength = content.Length;
	}

	protected override async Task SerializeToStreamAsync(Stream stream, TransportContext context)
	{
		if (content == null)
		{
			throw new InvalidOperationException("Content is null.");
		}
		if (contentConsumed)
		{
			if (!content.CanSeek)
			{
				throw new InvalidOperationException("Content already consumed.");
			}
			content.Position = 0L;
		}
		contentConsumed = true;
		byte[] buffer = new byte[bufferSize];
		long uploaded = 0L;
		while (true)
		{
			int length = await content.ReadAsync(buffer, 0, buffer.Length, cancellationToken).ConfigureAwait(false);
			if (length <= 0)
			{
				break;
			}
			await stream.WriteAsync(buffer, 0, length, cancellationToken).ConfigureAwait(false);
			uploaded += length;
			progressHandler?.Report(uploaded);
		}
	}

	protected override bool TryComputeLength(out long length)
	{
		length = content.Length;
		return true;
	}

	protected override void Dispose(bool disposing)
	{
		if (disposing)
		{
			content.Dispose();
		}
		base.Dispose(disposing);
	}
}
