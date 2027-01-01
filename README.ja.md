<!-- 本ファイルは中国語ベース版 README.zh-CN.md と同期しています。 -->

[English](README.md) | [简体中文](README.zh-CN.md) | 日本語

<p align="center">
  <img src="site/public/tenon-mark.png" width="96" height="96" alt="TenonAdmin">
</p>

<h1 align="center">TenonAdmin</h1>

<p align="center"><strong>3 行のコードで ASP.NET Core に導入できる管理画面フレームワーク。</strong></p>

<p align="center">NuGet で導入 · フォーク不要で拡張 · Vue 3 / React 19 フロントエンド</p>

<p align="center">
  <a href="https://www.nuget.org/packages/TenonAdmin"><img src="https://img.shields.io/nuget/v/TenonAdmin?logo=nuget&logoColor=white&color=004880" alt="NuGet"></a>
  <img src="https://img.shields.io/badge/.NET-10-512BD4" alt=".NET 10">
  <img src="https://img.shields.io/badge/ASP.NET_Core-512BD4?logo=dotnet&logoColor=white" alt="ASP.NET Core">
  <img src="https://img.shields.io/badge/Vue-3-4FC08D?logo=vuedotjs&logoColor=white" alt="Vue 3">
  <img src="https://img.shields.io/badge/Naive_UI-Vue-36AD6A" alt="Naive UI">
  <img src="https://img.shields.io/badge/React-19-61DAFB?logo=react&logoColor=20232A" alt="React 19">
  <img src="https://img.shields.io/badge/Ant_Design-6-0170FE?logo=antdesign&logoColor=white" alt="Ant Design 6">
  <img src="https://img.shields.io/badge/SqlSugar-ORM-2F6F9F" alt="SqlSugar ORM">
  <a href="https://github.com/Tenon-Net/TenonAdmin/actions/workflows/backend-ci.yml"><img src="https://img.shields.io/github/actions/workflow/status/Tenon-Net/TenonAdmin/backend-ci.yml?branch=dev" alt="dev バックエンドのビルド状況"></a>
  <a href="LICENSE"><img src="https://img.shields.io/github/license/Tenon-Net/TenonAdmin" alt="Apache License 2.0"></a>
</p>

<p align="center">
  <a href="#クイックスタート">クイックスタート</a> ·
  <a href="#スクリーンショット">スクリーンショット</a> ·
  <a href="https://tenonadmin.52moyu.net/login">オンラインデモ</a> ·
  <a href="https://tenon.52moyu.net/">ドキュメント</a> ·
  <a href="CHANGELOG.md">更新履歴</a>
</p>

## 概要

従来のオープンソース管理画面の多くは、フレームワークのソース一式をクローンし、その中に直接テーブルや業務ロジックを書き足す方式をとっています。半年も運用すると業務コードと基盤が密結合になり、上流のセキュリティ修正や新機能を取り込むのが難しくなります。

TenonAdmin はユーザー・ロール・組織・メニュー・ルート認可・データスコープを NuGet パッケージとして提供し、独立した Vue 3 / React 19 管理画面テンプレートと組み合わせます。ASP.NET Core プロジェクトにパッケージを追加すれば、`Program.cs` のコア記述は 3 行で済みます。

```csharp
builder.Services.AddTenonAdmin(builder.Configuration);
var app = builder.Build();
app.MapTenonAdmin();
```

既定ではローカル SQLite を使用し、初回起動時に DB 作成・テーブル構築・初期メニュー投入・特権管理者アカウント作成を自動で行うため、事前に DB サーバーを構築する必要はありません（完全な起動コードとフロントエンドの手順は[クイックスタート](#クイックスタート)を参照）。

顧客や注文などの業務エンティティと API はすべて自分のソリューション内に保持します。組み込み処理のカスタマイズは DI によるインターフェース差し替えや `virtual` メソッドのオーバーライドで行い、基盤の更新は NuGet バージョンで受け取れます。社内システムや運用管理画面の新規開発にも、既存の .NET サービスへの管理画面追加にも適しています。

## 主な特徴

### NuGet 配布により、フォークせず組み込み機能を差し替え可能

顧客管理などの業務モジュールを作る際、アカウント・組織ツリー・辞書・ファイルサービスは組み込み機能をそのまま利用し、自プロジェクトでは業務エンティティ・API・画面だけを保守します。ファイルの保存先をオブジェクトストレージへ切り替える、ログイン直後に業務チェックを追加するといったカスタマイズが必要な場合は、`AddTenonAdmin()` より前に同一インターフェースを登録するか、組み込みサービスを継承して対象の `virtual` メソッドだけをオーバーライドします。一部の変更のためにクラス全体をコピーする必要はありません（拡張パターンは[サービスの差し替えと拡張](skills/replace-service.md)を参照）。

```csharp
// AddTenonAdmin() より前に登録すると、組み込みの TryAdd 既定実装は自動的に退く
builder.Services.AddScoped<IFileStorage, MyOssFileStorage>();
builder.Services.AddTenonAdmin(builder.Configuration);
```

基盤の修正や機能改善は NuGet リリースとして提供されます。アップグレード時は[更新履歴](CHANGELOG.md)を確認し、独自の拡張箇所とフロントエンドの API 呼び出しを点検してください。

### ルート単位の権限管理とマルチ組織データスコープ

API やボタン認可のために独自の権限文字列テーブルを別途管理する必要はありません。正規化されたルート自体（例：`PUT:/api/v1/crm/customer/{id}`）が権限コードとなり、メニュー設定・フロントエンドのボタン・バックエンドの認可フィルターが同じ定義を共有するため、ルート変更時の定義漏れや乖離を防げます。

データスコープは「同じ API で誰がどの行を見られるか」を制御します。同じ顧客一覧でも、営業担当は自分の担当分のみ、部門長は自部門、上位責任者は配下部門を含む範囲、部門横断チームは指定した複数組織のレコードを参照できます。業務エンティティが `DataEntity` を継承していれば、リポジトリ経由の検索に現在のロール条件が自動適用されます（リポジトリを通さない生 SQL や独自データアクセス経路では、明示的な権限チェックが必要です）。役職ごとの分離動作は[マルチ組織データスコープの実演](https://github.com/Tenon-Net/tenon-example/blob/dev/docs/showcase-multi-org-data-scope.md)で確認できます。

### 独立構成の Vue 3 / React 19 フロントエンド

`web/` は Vue 3 + Naive UI、`web-react/` は React 19 + Ant Design 6 で構築されています。同じバックエンド API 契約に接続しつつ、フレームワーク間のコード共有はあえてゼロにしています。チームの技術スタックに合わせて片方を選ぶだけでよく、両スタック共通化の抽象コストや保守負担を抱え込みません。

高機能テーブル、辞書セレクト、組織・ユーザー選択、分割アップロード、権限ラッパーなどの業務部品は実装済みで（詳細は [Vue コンポーネント](web/COMPONENTS.md)・[React コンポーネント](web-react/COMPONENTS.md)を参照）、新規画面の検索・ページング・編集モーダル・ボタン制御にそのまま利用できます。バックエンド API 変更時は `npm run gen:api` で OpenAPI から TypeScript 型を再生成し、フィールド不整合をコンパイル時に検出できます。

### 軽量なコアと、必要な時だけ追加できる業務拡張

すべての管理画面に最初からワークフローや外部公開基盤が必要なわけではないため、コア 4 パッケージの依存先は `SqlSugarCore` と `Microsoft.*` のみに限定しています。

承認フローが必要になった段階で、同一バージョンの [`TenonAdmin.Workflow`](https://tenon.52moyu.net/guide/workflow) を追加します。ビジュアルデザイナーで承認者・条件/並列分岐・CC・ノード別の項目閲覧/編集権限を設定でき、申請・承認待ち・差し戻し・取下げ・転送・委任・承認者増減・タイムアウト監視まで Vue / React 両画面付きで利用できます（内蔵の AI 評価は参考意見の記録のみを行い、自動承認やフロー進行は行いません）。外部アプリ資格情報の発行、公開 API 認可、またはリトライ・手動対処付きのトランザクション内確実配信が必要な場合は [`TenonAdmin.Integration`](https://tenon.52moyu.net/guide/integration) を追加できます。

### AI アシスタントに規約を伝える開発 Skills を同梱

構造を把握していないコードベースで AI コーディングアシスタントにそのままモジュールを生成させると、エンティティ基底クラスの誤用、データスコープ漏れ、64 ビット Snowflake ID に対する `Number()` 変換での精度欠落などが起きがちです。リポジトリの [`skills/`](skills/README.md) には、モジュール追加・エンティティ定義・バックエンド CRUD・Vue/React 画面・Excel 入出力・サービス差し替えの手順と検証コマンドが整理されています。

Claude Code、Codex、Cursor などを利用する際は、事前に対象ドキュメントの読み込みを指定してください。

> `skills/new-module.md` を参照し、製品名・コード・分類・有効状態を持つ製品管理モジュールを追加してください。分類での絞り込み、Excel インポート/エクスポート、メニューとボタンの権限設定を含めてください。

Skills は人間と AI が共用する実装ガイドおよび参照テンプレートであり、レビュー不要のコード生成器ではありません。生成後は業務ルール、権限境界、テスト結果を確認してください。

## クイックスタート

バックエンドには **.NET 10 SDK** が必要で、フロントエンドには **Node.js 22.12 以上**を推奨します。すぐに動作を確認する場合はリポジトリのサンプルを実行し、自プロジェクトへ導入する場合は 2 節へ進んでください。

> フロントエンドテンプレートはバックエンドのバージョンと揃え、ワークフローや Excel などのオプション拡張も `TenonAdmin` 本体と同一バージョンを使用してください。バージョン更新前には[更新履歴](CHANGELOG.md)を確認してください。

### 1. リポジトリのサンプル一式を実行

`dev` ブランチをクローンし、リポジトリルートからサンプルバックエンドを起動します。

```bash
git clone --branch dev --single-branch https://github.com/Tenon-Net/TenonAdmin.git
cd TenonAdmin
dotnet run --project backend/samples/MinimalHost
```

バックエンドは既定で `http://localhost:5100` を待ち受け、ローカル SQLite のテーブル作成と `superAdmin` アカウントの初期化を自動で行います。

ローカル開発環境での初回作成時にのみ使用します。

| 既定のアカウント | 既定のパスワード |
| --- | --- |
| `superAdmin` | `Tenon@123456` |

`TenonAdmin:Seed:AdminPassword` を設定した場合は、その値を使います。フロントエンドの開発モードでは既定のパスワードが入力済みです。既存のデータベースでは現在のパスワードを使います。[サンプルホストの設定](backend/samples/MinimalHost/Program.cs)

別のターミナルを開き、リポジトリルートからいずれかのフロントエンドを起動します（同じバックエンドプロセスを共有します）。

**Vue（`web/`）：**

```bash
cd web
npm install
npm run dev
```

`http://localhost:5175` を開いてログインします。

**React（`web-react/`）：**

```bash
cd web-react
npm install
npm run dev
```

`http://localhost:5174` を開き、同じアカウントでログインします。

### 2. 自分の ASP.NET Core プロジェクトに導入

バックエンドプロジェクトのディレクトリでメインパッケージをインストールします。

```bash
dotnet add package TenonAdmin
```

新規ホストの最小 `Program.cs` は次のとおりです。

```csharp
using TenonAdmin.AspNetCore;

var builder = WebApplication.CreateBuilder(args);

// フレームワークサービスの登録と管理 API のマウント
builder.Services.AddTenonAdmin(builder.Configuration);
var app = builder.Build();
app.MapTenonAdmin();

app.Run();
```

既存プロジェクトへ組み込む場合は、既存の設定・サービス登録・業務ルートを維持したまま、`AddTenonAdmin` と `MapTenonAdmin` を起動フローに統合します。

管理画面には対応バージョンの Vue または React テンプレートを使用します。既定 DB は SQLite であり、MySQL・SQL Server・PostgreSQL への切り替えは設定で DB 種別と接続文字列を指定するだけで完了します（プロジェクトテンプレートと詳細設定は[導入ガイド](https://tenon.52moyu.net/guide/getting-started)を参照）。Excel 入出力、外部ログイン、Redis、ワークフロー、`TenonAdmin.Integration` などは必要に応じて追加してください。なお `TenonAdmin.Integration` は `TenonAdmin` メタパッケージに含まれないため、アプリ資格情報・公開 API・外部呼び出し記録・確実な配信を有効化する際は[システム連携ドキュメント](https://tenon.52moyu.net/guide/integration)を参照してください。

## 機能一覧

| 分類 | 主な機能 |
| --- | --- |
| ユーザーと組織 | ユーザー、ロール、組織ツリー、役職、兼務組織、オンラインセッション確認・強制ログアウト |
| 権限とデータスコープ | メニュー・ボタン・ルート単位の API 認可。全件・自組織・自組織と配下・本人のみ・指定組織の 5 種類のデータ範囲 |
| ログインとセキュリティ | パスワード認証、画像 CAPTCHA、ログインロック、レート制限。設定で有効化可能な TOTP 二要素認証・Cookie+CSRF セッション、必要に応じた SMS・WeCom/DingTalk/Feishu/GitHub/WeChat ログイン連携 |
| 運用管理 | マルチアプリポータル、データ辞書、システム設定、お知らせ、リアルタイム通知、操作/ログイン/例外ログ、ごみ箱 |
| ファイル管理 | アップロード/ダウンロード、署名付き直リンク、分割・再開可能アップロード、重複排除による即時アップロード、S3 互換ストレージ拡張（オプション） |
| Excel 入出力（オプション） | 取込テンプレート生成、データプレビュー、セル単位検証、業務キー重複チェック、エラーレポート出力、出力列選択 |
| 定期ジョブ | Cron・固定間隔・単発実行。C# コード・HTTP・SQL ジョブ（SQL ジョブは設定での明示的有効化が必要）、実行ログ、タイムアウト、リトライ、失敗アラート |
| 承認ワークフロー（オプション） | ビジュアルフロー設計、動的フォーム、ノード別項目読み書き権限、承認処理および承認者増減/転送/委任、タイムアウト処理、実行監視 |
| システム連携（オプション） | 外部アプリ資格情報と API キー、公開 API とデータ範囲の権限付与、外部呼び出し記録、自動リトライと手動処理に対応したトランザクション内確実配信 |
| フロントエンド | 独立した Vue 3 / React 19 テンプレート、中英切り替え、ライト/ダークテーマ、レイアウト設定、業務コンポーネント、OpenAPI 型自動生成 |
| データ層とデプロイ | SQLite・MySQL・SQL Server・PostgreSQL、複数 DB 接続、独立 Worker プロセス、Docker マルチレプリカ、ヘルスチェック、Redis キャッシュ拡張 |

本番環境のセキュリティ基準とマルチレプリカ構成は[デプロイガイド](docs/deployment.md)を参照してください。ワークフローから外部システムへメッセージを配信する場合は、実際の送信トランスポート実装が必要です（詳細は[ワークフローのドキュメント](https://tenon.52moyu.net/guide/workflow)を参照）。

## スクリーンショット

サムネイルをクリックすると原寸表示になります。

<!-- 1 行 2 枚、リポジトリ内の等倍サムネイルを使用。追加時は原寸画像とサムネイルを同期すること。 -->
<table>
  <tr>
    <td width="50%" align="center" valign="top">
      <a href="docs/screenshots/vue-admin.png"><img src="docs/screenshots/thumbs/vue-admin.png" alt="Vue ユーザー管理" width="480"></a>
      <br>Vue ユーザー管理
    </td>
    <td width="50%" align="center" valign="top">
      <a href="docs/screenshots/react-admin.png"><img src="docs/screenshots/thumbs/react-admin.png" alt="React ユーザー管理" width="480"></a>
      <br>React ユーザー管理
    </td>
  </tr>
  <tr>
    <td width="50%" align="center" valign="top">
      <a href="docs/screenshots/role-permissions.png"><img src="docs/screenshots/thumbs/role-permissions.png" alt="ロール権限" width="480"></a>
      <br>ロール権限
    </td>
    <td width="50%" align="center" valign="top">
      <a href="docs/screenshots/org-management.png"><img src="docs/screenshots/thumbs/org-management.png" alt="組織管理" width="480"></a>
      <br>組織管理
    </td>
  </tr>
  <tr>
    <td width="50%" align="center" valign="top">
      <a href="docs/screenshots/dictionary.png"><img src="docs/screenshots/thumbs/dictionary.png" alt="辞書管理" width="480"></a>
      <br>辞書管理
    </td>
    <td width="50%" align="center" valign="top">
      <a href="docs/screenshots/file-management.png"><img src="docs/screenshots/thumbs/file-management.png" alt="ファイル管理" width="480"></a>
      <br>ファイル管理
    </td>
  </tr>
  <tr>
    <td width="50%" align="center" valign="top">
      <a href="docs/screenshots/scheduled-jobs.png"><img src="docs/screenshots/thumbs/scheduled-jobs.png" alt="定期ジョブ" width="480"></a>
      <br>定期ジョブ
    </td>
    <td width="50%" align="center" valign="top">
      <a href="docs/screenshots/workflow-pending.png"><img src="docs/screenshots/thumbs/workflow-pending.png" alt="承認待ち" width="480"></a>
      <br>承認待ち
    </td>
  </tr>
  <tr>
    <td width="50%" align="center" valign="top">
      <a href="docs/screenshots/workflow-designer.png"><img src="docs/screenshots/thumbs/workflow-designer.png" alt="フローデザイナー" width="480"></a>
      <br>フローデザイナー
    </td>
    <td width="50%" align="center" valign="top">
      <a href="docs/screenshots/workflow-approval.png"><img src="docs/screenshots/thumbs/workflow-approval.png" alt="承認の詳細" width="480"></a>
      <br>承認の詳細
    </td>
  </tr>
  <tr>
    <td width="50%" align="center" valign="top">
      <a href="docs/screenshots/integration-apps.png"><img src="docs/screenshots/thumbs/integration-apps.png" alt="接続アプリ" width="480"></a>
      <br>接続アプリ
    </td>
    <td width="50%" align="center" valign="top">
      <a href="docs/screenshots/delivery-tasks.png"><img src="docs/screenshots/thumbs/delivery-tasks.png" alt="確実な配信" width="480"></a>
      <br>確実な配信
    </td>
  </tr>
</table>

最下段の 2 枚はオプションパッケージ `TenonAdmin.Integration` の画面です（左が外部接続アプリの資格情報と API 権限管理、右が確実な配信タスクキューとリトライ履歴）。有効化手順は[システム連携](https://tenon.52moyu.net/guide/integration)を参照してください。

## ドキュメントと業務サンプル

独立リポジトリ [tenon-example](https://github.com/Tenon-Net/tenon-example) では、実プロジェクトにおける業務コードの構成例を公開しています。バックエンドは NuGet で TenonAdmin を参照し、フロントエンドは管理画面テンプレート上に CRM モジュールを実装しており、層分けや拡張実装の参考になります。

[オンラインデモ](https://tenonadmin.52moyu.net/login)はこのサンプルリポジトリを独立デプロイした環境であり、機能バージョンはサンプル側に準拠します。本リポジトリ `dev` ブランチの未リリース変更を試す場合は、ローカルで `MinimalHost` を実行してください。

| 目的 | ドキュメント |
| --- | --- |
| パッケージ導入・DB 設定・プロジェクトテンプレート利用 | [クイックスタート](https://tenon.52moyu.net/guide/getting-started) |
| 業務モジュールを新規追加する | [モジュール開発手順](skills/new-module.md) · [開発 Skills 一覧](skills/README.md) |
| フロントエンド部品と画面実装パターンを確認する | [Vue コンポーネント](web/COMPONENTS.md) · [React コンポーネント](web-react/COMPONENTS.md) |
| 組み込みサービスを差し替え・拡張する | [サービスの差し替えと拡張](skills/replace-service.md) |
| Excel 入出力や承認フローを組み込む | [Excel インポート・エクスポート](skills/wire-import-export.md) · [承認ワークフロー](https://tenon.52moyu.net/guide/workflow) |
| バックエンドの層構造・認可パイプライン・データ層を理解する | [バックエンドアーキテクチャ](https://tenon.52moyu.net/backend/architecture) |
| 本番設定・マルチレプリカデプロイ・バージョン更新 | [デプロイガイド](docs/deployment.md) · [更新履歴](CHANGELOG.md) |

<details>
<summary>リポジトリ構成</summary>

```text
TenonAdmin/
├── backend/
│   ├── src/          バックエンド各 NuGet パッケージのソース
│   ├── samples/      ローカルサンプルホストと独立 Worker ホスト
│   └── tests/        バックエンド単体・結合テスト
├── web/              Vue 3 + Naive UI 管理画面テンプレート
├── web-react/        React 19 + Ant Design 6 管理画面テンプレート
├── templates/        dotnet new バックエンドプロジェクトテンプレート
├── skills/           開発手順書と参照コード（人間・AI 共用）
├── site/             VitePress ドキュメントサイトのソース
└── docs/             設計判断（ADR）、デプロイ手順、アップグレード資料
```

</details>

## コントリビューション

日常の開発は `dev` ブランチで行っています。不具合報告や設計提案は [Issue](https://github.com/Tenon-Net/TenonAdmin/issues) へ、利用バージョン・再現手順・関連ログを添えて投稿してください。コード変更の PR は `dev` ブランチ宛てにお願いします。

## 著作権とライセンス

Copyright © Tenon-Net

本プロジェクトは [Apache License 2.0](LICENSE) のもとで公開されており、商用利用・改変・再配布が可能です。

本プロジェクトまたは派生物を再配布する際は、ライセンスの写しを同梱し、変更したファイルに変更の旨を明記し、配布するソースコードに該当する著作権・特許・商標・帰属表示を保持してください（`NOTICE` ファイルが含まれる場合はライセンス第 4 条に従ってください）。

サードパーティ製コンポーネントおよびアセットには、それぞれのライセンスが適用されます。
