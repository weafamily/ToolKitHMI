using System;
using System.Collections.Generic;
using System.Threading;
using Allinone.Services.Can.Abstractions;
using Allinone.Services.Can.Common;

namespace Allinone.Services.Can.Dbc
{
    /// <summary>
    /// <see cref="IDbcService"/> 的默认实现。
    /// <para>
    /// 数据库引用用 Volatile 读写：加载/清除在 UI 线程，解码在报文派发线程，
    /// 单次引用替换即可保证可见性，无需锁住解码热路径。
    /// </para>
    /// </summary>
    public sealed class DbcService : IDbcService
    {
        private readonly DbcParser _parser = new();
        private DbcDatabase? _database;
        private string? _loadedPath;

        /// <inheritdoc />
        public DbcDatabase? Database => Volatile.Read(ref _database);

        /// <inheritdoc />
        public string? LoadedPath => Volatile.Read(ref _loadedPath);

        /// <inheritdoc />
        public DbcDatabase Load(string filePath)
        {
            if (string.IsNullOrWhiteSpace(filePath))
                throw new ArgumentException("DBC 文件路径不能为空", nameof(filePath));

            string content = DbcParser.ReadFileText(filePath);
            var database = _parser.Parse(content, System.IO.Path.GetFileName(filePath));

            Volatile.Write(ref _database, database);
            Volatile.Write(ref _loadedPath, filePath);
            return database;
        }

        /// <inheritdoc />
        public void Clear()
        {
            Volatile.Write(ref _database, null);
            Volatile.Write(ref _loadedPath, null);
        }

        /// <inheritdoc />
        public IReadOnlyList<DecodedSignal> Decode(CanMessage message)
        {
            var database = Database;
            if (database == null || message == null)
                return Array.Empty<DecodedSignal>();

            var frame = database.FindFrame(message.Id, message.IsExtended);
            return frame?.Decode(message) ?? Array.Empty<DecodedSignal>();
        }
    }
}
