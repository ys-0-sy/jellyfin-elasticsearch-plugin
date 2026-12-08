<img src="assets/icon.svg" width="64" height="64" alt="">

# Jellyfin OpenSearch Plugin (`Jellyfin.Plugin.OpenSearch`)

Jellyfin 12.4.0+ の公式検索プロバイダー API (`IExternalSearchProvider` / `ISearchProvider`) を実装し、検索処理を OpenSearch にオフロードして検索速度と検索精度（日本語・タイポ耐性・部分一致・多フィールド重み付け）を大幅に向上させるプラグインです。

## 主な機能

- **Jellyfin 12.4.0 ネイティブ統合**: `IExternalSearchProvider` / `ISearchProvider` 実装により、標準の `SqlSearchProvider` より高い優先度で検索リクエストを処理（`IncludeItemTypes`, `ExcludeItemTypes`, `MediaTypes`, サブツリー `ParentId` スコープ完全準拠）。
- **追加外部 DLL 依存ゼロ**: `HttpClient` + `System.Text.Json` ベースの専用 OpenSearch クライアントにより、`Jellyfin.Plugin.OpenSearch.dll` 単体で動作し、ホスト側アセンブリとのバージョン衝突を防止。
- **日本語・多言語ハイブリッド検索**:
  - `AnalyzerMode = Auto` で OpenSearch 側の `analysis-kuromoji` プラグイン有無を自動検出。
  - Kuromoji あり: 日本語形態素解析 (`kuromoji_tokenizer`) + `cjk_width` + `edge_ngram` (前方一致) + `ngram` (部分一致)。
  - Kuromoji あり: **読み仮名検索** に対応。タイトル・シリーズ名・アーティスト・人物名の読み（カタカナ）を `name.reading` などのサブフィールドに索引し、「きみのなは」→「君の名は。」、「かみかくし」→「千と千尋の神隠し」のようにひらがな/カタカナで検索できます（濁点・半濁点の有無は区別しません）。クエリがかなのみの場合に自動で有効になります。既存インデックスへの反映にはフル再インデックスが必要です。
  - Kuromoji なし: OpenSearch 標準ビルトインの `cjk_width` + `cjk_bigram` + `edge_ngram` + `ngram` で追加プラグインなしでも高精度な日本語検索を実現。
  - 完全一致・前方一致・フレーズ一致・ファジー検索（タイポ許容）・年号検索・外部プロバイダー ID 検索（IMDb / TMDb 等）を重み付けスコアリング。
- **ゼロダウンタイム再インデックス**: タイムスタンプ付き物理インデックスを作成・バルク投入後に OpenSearch Alias をアトミック切替し、旧インデックスを自動削除。
- **リアルタイム差分同期**: `ILibraryManager` の `ItemAdded` / `ItemUpdated` / `ItemRemoved` イベントを購読し、1.5 秒デバウンス付きバッチ処理で自動同期。
- **自動フォールバック（サーキットブレーカー）**: OpenSearch 接続障害やタイムアウト時は指定秒数の間自動的に Jellyfin 標準 SQL 検索へフォールバックし、検索機能が停止しないように保護。
- **認証情報の非永続設計**: パスワード・API キー・トークンはプラグイン設定 XML には一切保存しません。環境変数または管理画面のインメモリ一時設定（再起動で自動消去）で供給できます。

## 複合検索（ピープル + タイトルなど）

「新海誠 天気」「keanu matrix」「宮崎駿 2001」のように、人物・タイトル・シリーズ・年などを組み合わせた検索に対応しています。

- 半角/全角スペースで区切られた各語が、いずれかのフィールド（タイトル・人物・アーティスト・シリーズ・ジャンル・タグ・スタジオ・年）にマッチする作品を上位に表示します。各語は全文・前方一致・N-gram 部分一致・タイポ許容・読み仮名（かなの場合）・年のどれでマッチしても構いません。
- `cross_fields` により、スペースなしの入力（例:「新海誠天気の子」）も形態素解析で語に分割して複数フィールドを横断して照合します。
- 一部の語しか一致しない作品も従来どおりヒットしますが、全語が一致する作品より下位になります。

## Elasticsearch 互換性

OpenSearch と Elasticsearch の共通 REST API（`_bulk` / `_search` / `_aliases` / `_cat/plugins` など）のみを使用しているため、Elasticsearch 9.x でも動作します（Elasticsearch 9.6.0 + `analysis-kuromoji` で実機検証済み）。

実機に対する結合テストは、環境変数を指定したときだけ実行されます（未指定時はスキップ）:

```bash
JF_SEARCH_LIVE_URL=https://elasticsearch.example.local \
JELLYFIN_OPENSEARCH_USERNAME=elastic JELLYFIN_OPENSEARCH_PASSWORD=... \
dotnet test --filter "FullyQualifiedName~LiveClusterTests"
```

既存の本番インデックスに対する読み取り専用の複合検索チェック（ランダムサンプルの「人物 + タイトル断片」で順位と応答時間を計測）は `JF_SEARCH_LIVE_INDEX=jellyfin-items` を追加して `LiveExistingIndexTests` を実行します。

テストは使い捨てインデックスを作成し、終了時に削除します。

## 要件

- Jellyfin Server **12.4.0** (`.NET 10.0`)
- OpenSearch **2.x** または **3.x**
- ビルド環境: .NET 10 SDK 以上

## ビルド方法

```bash
dotnet build Jellyfin.Plugin.OpenSearch/Jellyfin.Plugin.OpenSearch.csproj -c Release
```

ビルド成果物:
- `Jellyfin.Plugin.OpenSearch/bin/Release/net10.0/Jellyfin.Plugin.OpenSearch.dll`

テスト実行:

```bash
dotnet test Jellyfin.Plugin.OpenSearch.Tests/Jellyfin.Plugin.OpenSearch.Tests.csproj
```

## Jellyfin へのインストール

1. Jellyfin サーバーのプラグインディレクトリ配下に `OpenSearch` フォルダを作成し、ビルドした `Jellyfin.Plugin.OpenSearch.dll` を配置します。
   - Linux / Docker の一般的なパス: `<jellyfin-config>/plugins/OpenSearch/Jellyfin.Plugin.OpenSearch.dll`
2. Jellyfin サーバーを再起動します。
3. Jellyfin 管理ダッシュボード (`https://jellyfin.local.ys-0-sy.com`) → **プラグイン** → **OpenSearch** を開きます。
4. OpenSearch URL（例: `http://127.0.0.1:9200`）とインデックス名を設定して保存します。
5. 認証が必要な場合は以下のいずれかで供給します（ディスクには保存されません）:
   - **環境変数**: Jellyfin サーバーの環境変数に `JELLYFIN_OPENSEARCH_USERNAME` / `JELLYFIN_OPENSEARCH_PASSWORD`（Basic 認証）または `JELLYFIN_OPENSEARCH_API_KEY`（API Key / Bearer）を設定。
   - **インメモリ一時設定**: プラグイン設定画面の「インメモリ一時認証情報」に入力し「メモリに適用」をクリック（Jellyfin 再起動で自動消去）。
6. 「接続テスト」で疎通を確認し、「今すぐフル再インデックス」を実行します（または「スケジュールされたタスク」→「Reindex OpenSearch Library」を実行）。

## ローカル検証用 OpenSearch の起動（任意）

```bash
docker compose -f docker/docker-compose.opensearch.yml up -d
```

日本語形態素解析 (`analysis-kuromoji`) 入りイメージをビルドする場合:

```bash
docker build -f docker/Dockerfile.opensearch-kuromoji -t opensearch-kuromoji:2.18.0 docker/
```

## 管理 REST API（管理者権限必須）

| メソッド | エンドポイント | 説明 |
|---|---|---|
| `GET` | `/OpenSearch/Status` | 接続状態・クラスタ情報・インデックス統計・サーキットブレーカー状態を取得（認証情報は返しません） |
| `POST` | `/OpenSearch/TestConnection` | 接続テスト（リクエスト内の一時認証情報で検証可能、保存しません） |
| `POST` | `/OpenSearch/RuntimeCredentials` | インメモリ一時認証情報を設定（再起動で消去） |
| `DELETE` | `/OpenSearch/RuntimeCredentials` | インメモリ一時認証情報を消去 |
| `POST` | `/OpenSearch/Reindex` | フル再インデックスをバックグラウンド起動 |
| `GET` | `/OpenSearch/SearchPreview?q=...&limit=20` | OpenSearch 直接検索のレイテンシ・スコア・ヒット一覧を確認 |
