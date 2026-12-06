using System;
using System.Collections.Generic;
using System.Threading;
using CatCore.Models.Bilibili;

namespace CatCore.Services.Bilibili
{
	/// <summary>
	/// Combines rapid repeated gifts of the same user (e.g. 30 single "小心心") into one message.
	/// A batch is flushed once no new gift arrived within the window, but at the latest after <see cref="MaxBatchDuration"/>.
	/// </summary>
	internal sealed class BilibiliGiftAggregator : IDisposable
	{
		private static readonly TimeSpan MaxBatchDuration = TimeSpan.FromSeconds(10);

		private readonly Action<BilibiliMessage> _flush;
		private readonly object _lock = new();
		private readonly Dictionary<string, Batch> _batches = new();
		private bool _disposed;

		public BilibiliGiftAggregator(Action<BilibiliMessage> flush)
		{
			_flush = flush;
		}

		public void Add(BilibiliMessage message, TimeSpan window)
		{
			var gift = message.Gift;
			if (gift == null)
			{
				_flush(message);
				return;
			}

			var key = message.Sender.Id + "|" + gift.GiftId;
			lock (_lock)
			{
				if (_disposed)
				{
					return;
				}

				if (_batches.TryGetValue(key, out var batch))
				{
					batch.Count += gift.Count;
					batch.TotalPrice += gift.TotalPrice;
					// Debounce, but never postpone beyond the max batch duration
					var remaining = MaxBatchDuration - (DateTime.UtcNow - batch.StartedAt);
					batch.Timer.Change(remaining < window ? (remaining > TimeSpan.Zero ? remaining : TimeSpan.Zero) : window, Timeout.InfiniteTimeSpan);
					return;
				}

				var newBatch = new Batch(message, gift.Count, gift.TotalPrice, DateTime.UtcNow);
				newBatch.Timer = new Timer(_ => Flush(key), null, window, Timeout.InfiniteTimeSpan);
				_batches[key] = newBatch;
			}
		}

		private void Flush(string key)
		{
			Batch batch;
			lock (_lock)
			{
				if (!_batches.TryGetValue(key, out batch!))
				{
					return;
				}

				_batches.Remove(key);
				batch.Timer.Dispose();
			}

			var message = batch.Count == batch.First.Gift!.Count
				? batch.First
				: BilibiliMessageParser.WithGift(batch.First, batch.First.Gift.WithCount(batch.Count, batch.TotalPrice));
			_flush(message);
		}

		/// <summary>
		/// Emits all pending batches immediately.
		/// </summary>
		public void FlushAll()
		{
			List<string> keys;
			lock (_lock)
			{
				keys = new List<string>(_batches.Keys);
			}

			foreach (var key in keys)
			{
				Flush(key);
			}
		}

		public void Dispose()
		{
			lock (_lock)
			{
				_disposed = true;
				foreach (var batch in _batches.Values)
				{
					batch.Timer.Dispose();
				}

				_batches.Clear();
			}
		}

		private sealed class Batch
		{
			public BilibiliMessage First { get; }
			public int Count { get; set; }
			public decimal TotalPrice { get; set; }
			public DateTime StartedAt { get; }
			public Timer Timer { get; set; } = null!;

			public Batch(BilibiliMessage first, int count, decimal totalPrice, DateTime startedAt)
			{
				First = first;
				Count = count;
				TotalPrice = totalPrice;
				StartedAt = startedAt;
			}
		}
	}
}
