using Newtonsoft.Json; //json形式への変換
using System.IO; //フォルダ操作機能
using System; //基本的な機能
using System.Collections.Generic; //リストや辞書
using System.Linq; //リスト内の検索・抽出
using System.Net.Http; // HTTP通信に必要
using System.Threading.Tasks; // 並列処理に必要
using System.Reflection; // DLLの配置パス取得に必要

namespace NckRfidService
{
    // インターフェース定義(ルール決め)
    public interface IMemberService //会員情報関係
    {
        (bool IsMember, bool IsRecycling) CheckMemberAndStatus(string memberId);
        bool UpdateStatus(string memberId, bool isRecycling); //利用状態の更新の可否を返す
        (bool Success, int AddedPoints) UpdatePoints(string memberId, int countedBottles); 
    }

    public interface ISensorControl //センサー制御
    {
        void StartDetection(); 
        int GetCountedBottles(); 
    }

    // ログに記録されたJSON形式に対応する構造体
    public class LogRequest
    {
        public string? msgkbn { get; set; }
        public string? deviceid { get; set; }
        public string? termid { get; set; }
        public string? antenna { get; set; }
        public string? senddate { get; set; }
        public string? checkdate { get; set; }
        public string? tagtid { get; set; }
        public string? tagpc { get; set; }
        public string? tagdat { get; set; } // この部分をIDとして使用する
        public string? tagusr { get; set; }
        public string? tagphase { get; set; }
        public string? tagraw { get; set; }
    }

    public abstract class CoreFuncExBase //基本仕様．これを継承していく
    {
        public enum RESULTCODE
        {
            SUCCESS = 0, 
            ERR_CORE = -1, 
            ERR_FUNCEX = -1001 
        }
        abstract public int ExFunc(string[] param, string json); //必ずCoreFuncExはこれを実装しないといけない
    }

    // Bravepiからの応答JSONのための構造体
    public class BravepiResponse
    {
        public int deviceId { get; set; }
        public string? deviceName { get; set; }
        public string? time { get; set; }
        public List<int>? values { get; set; } // [1922] のようにカウント値が入る
        public List<int>? count { get; set; }
    }

    // BravepiのAPI応答を配列と定義
    public class BravepiSensorData : List<BravepiResponse> { }

    // ログ出力を一括管理する共通クラス
    public static class Logger
    {
        private const string LogFileName = @"LOG\PBL_RecycleBox_Log.txt";

        public static void Write(string message)
        {
            string baseDir = AppDomain.CurrentDomain.BaseDirectory;
            string logFilePath = Path.Combine(baseDir, LogFileName);
            
            try
            {
                string directory = Path.GetDirectoryName(logFilePath)!;
                if (!Directory.Exists(directory))
                {
                    Directory.CreateDirectory(directory);
                }
                File.AppendAllText(logFilePath, $"[{DateTime.Now:HH:mm:ss}] {message}{Environment.NewLine}");
            }
            catch { /* ログ書き込み失敗は無視 */ }
        }
    }


    // メインの処理
    public class CoreFuncEx : CoreFuncExBase 
    {
        // クラスの実体化？
        private readonly IMemberService _memberService = new FileMemberService(); 

        private readonly ISensorControl _sensorControl = new BravepiSensorControl(); 
        // private readonly ISensorControl _sensorControl = new DemoSensorControl();
        private const string LogFileName = @"LOG\PBL_RecycleBox_Log.txt"; 

        // ヘルパー関数: ログの書き込み
        // private void LogStep(string message)
        // {
        //     // 実行ファイルと同じディレクトリのLOGサブフォルダにパスを構築
        //     // string baseDir = Path.GetDirectoryName(Assembly.GetExecutingAssembly().Location) ?? AppDomain.CurrentDomain.BaseDirectory;
        //     string baseDir = AppDomain.CurrentDomain.BaseDirectory; // 上記の書き方より良いらしい
        //     string logFilePath = Path.Combine(baseDir, LogFileName);
            
        //     try
        //     {
        //         // ディレクトリの存在を確認し、なければ作成
        //         string directory = Path.GetDirectoryName(logFilePath)!;
        //         if (!Directory.Exists(directory))
        //         {
        //             Directory.CreateDirectory(directory);
        //         }
        //         File.AppendAllText(logFilePath, $"[{DateTime.Now:HH:mm:ss}] {message}{Environment.NewLine}");
        //     }
        //     catch (Exception)
        //     {
        //         // ログ書き込み自体が失敗した場合（ここでは無視）
        //     }
        // }
        
        public override int ExFunc(string[] param, string json) 
        {
            int ret = (int)RESULTCODE.ERR_FUNCEX; //返り値の初期値をエラーに
            string tagID = ""; 
            
            Logger.Write("--- EXFUNC START ---"); //メイン処理の開始を記録

            try 
            {
                var logRequestData = JsonConvert.DeserializeObject<LogRequest>(json); //受け取ったjson文字列をLogRequestクラスの形に変換
                Console.WriteLine($"logRequestData.tagdat: {logRequestData}"); //デバッグ用出力
               
                if (logRequestData?.tagdat != null) // 修正後: tagdatからタグIDを取得し、区切り文字":"を削除して代入
                {
                    // tagdatから":"を削除して大文字に変換
                    tagID = logRequestData.tagdat.Replace(":", "").ToUpper();
                }
                else
                {
                    tagID = "";
                }

                if (string.IsNullOrEmpty(tagID)) 
                {
                    Logger.Write($"エラー: TAGIDが見つかりません。JSON: {json}");
                    return (int)RESULTCODE.ERR_FUNCEX;
                }

                (bool IsMember, bool IsRecycling) status = _memberService.CheckMemberAndStatus(tagID); 

                if (!status.IsMember) 
                {
                    Logger.Write($"警告: 非会員アクセス (ID: {tagID})");
                    return (int)RESULTCODE.ERR_FUNCEX;
                }

                if (!status.IsRecycling) // 1回目 (利用中でない場合) -> 利用開始処理
                {
                    ret = HandleStartSession(tagID);
                }
                else // 2回目 (利用中の場合) -> 利用終了処理
                {
                    ret = HandleEndSession(tagID);
                }
            }
            catch (Exception ex) //try内でエラーが発生した場合の処理
            {
                Logger.Write($"致命的エラー (ID: {tagID}): {ex.ToString()}");
                return (int)RESULTCODE.ERR_FUNCEX;
            }
            
            Logger.Write($"--- EXFUNC END, RetCode: {ret} ---");
            return ret;
        }

        // 1回目のタッチ（利用開始）の処理
        private int HandleStartSession(string tagID)
        {
            if (_memberService.UpdateStatus(tagID, true)) //利用中(true)に更新成功の場合if内の処理を実行
            {
                _sensorControl.StartDetection(); // センサーの検知開始（物理的にセンサーが開始するわけではない）
                Logger.Write($"セッション開始 (ID: {tagID})。状態を[利用中]に更新。");
                return (int)RESULTCODE.SUCCESS;
            }
            Logger.Write($"エラー: セッション開始時のDB更新に失敗 (ID: {tagID})");
            return (int)RESULTCODE.ERR_FUNCEX;
        }

        // 2回目のタッチ（利用終了）の処理
        private int HandleEndSession(string tagID)
        {
            // Bravepiセンサーの測定結果からカウント数を取得
            int countedBottles = _sensorControl.GetCountedBottles();
            
            if (countedBottles == 0)
            {
                Logger.Write($"警告: 0本のためポイント計算スキップ (ID: {tagID})。状態を[未利用]にリセット。");
                _memberService.UpdateStatus(tagID, false); // 状態だけリセット
                return (int)RESULTCODE.SUCCESS;
            }

            // ポイント計算・加算とDBの利用状況を「利用中でない (false)」に更新
            (bool success, int addedPoints) result = _memberService.UpdatePoints(tagID, countedBottles);
            
            if (result.success)
            {
                Logger.Write($"セッション終了 (ID: {tagID})。{countedBottles}本で {result.addedPoints} ポイント加算。");
                return (int)RESULTCODE.SUCCESS;
            }

            Logger.Write($"エラー: セッション終了時の情報更新に失敗 (ID: {tagID})");
            return (int)RESULTCODE.ERR_FUNCEX;
        }
    }

    // jsonファイルを使った疑似データベース
    public class FileMemberService : IMemberService
    {
        private const string MemberFilePath = "MemberData.json"; //constでファイル名の変更を不可に
        
        private class MemberRecord //会員データの構造を定義
        {
            public string Id { get; set; } = string.Empty; 
            public bool IsMember { get; set; }
            public bool IsRecycling { get; set; }
            public int Points { get; set; }
        }

        private Dictionary<string, MemberRecord> LoadMembers() //会員データを辞書形式に変換
        {
            // 実行ファイルと同じディレクトリからファイルを読み込む
            if (!File.Exists(MemberFilePath))
            {
                // ファイルがない場合は初期データを作成
                return new Dictionary<string, MemberRecord>()
                {
                    { "046579A6722681", new MemberRecord { Id = "046579A6722681", IsMember = true, IsRecycling = false, Points = 100 } }// 例としてタグIDを使用 
                };
            }
            string json = File.ReadAllText(MemberFilePath);
            return JsonConvert.DeserializeObject<Dictionary<string, MemberRecord>>(json) ?? new Dictionary<string, MemberRecord>();
        }

        private void SaveMembers(Dictionary<string, MemberRecord> members) //辞書形式のデータをファイルに書き込む
        {
            string json = JsonConvert.SerializeObject(members, Formatting.Indented); //辞書形式のデータ(members)をjson形式に変換
            File.WriteAllText(MemberFilePath, json); //ファイル全体を上書き
        }

        public (bool IsMember, bool IsRecycling) CheckMemberAndStatus(string memberId)
        {
            var members = LoadMembers(); //都度最新データを読み取り，初期値とする
            if (members.ContainsKey(memberId)) //TAGIDがキーとして存在するかチェック
            {
                var record = members[memberId]; //IDに紐づく会員情報をrecordに格納
                return (record.IsMember, record.IsRecycling);
            }
            return (false, false); // IDが存在しない場合は会員ではなく，利用中でもないと返す
        }

        public bool UpdateStatus(string memberId, bool isRecycling)
        {
            var members = LoadMembers();
            if (members.ContainsKey(memberId) && members[memberId].IsMember) //IDが辞書内に存在かつ会員である場合
            {
                members[memberId].IsRecycling = isRecycling; //新しい利用状態に更新
                SaveMembers(members); //データファイルを更新
                return true; 
            }
            return false; 
        }

        public (bool Success, int AddedPoints) UpdatePoints(string memberId, int countedBottles)
        {
            var members = LoadMembers();
            if (members.ContainsKey(memberId) && members[memberId].IsMember)
            {
                int addedPoints = countedBottles * 10; 
                members[memberId].Points += addedPoints;
                members[memberId].IsRecycling = false; // ポイント加算後、状態をリセット
                SaveMembers(members);
                
                return (true, addedPoints);
            }
            return (false, 0);
        }
    }

    // Bravepiセンサー
    public class BravepiSensorControl : ISensorControl
    {
        private const string SensorApiUrl = "http://192.168.11.3:1880/api/v2/device/sensor/value?deviceName=new&sensorType=260&accessType=1"; //センサーのURLを指定
        private static readonly HttpClient client = new HttpClient(); //HTTPリクエストを送受信するために必要なクラス

        private int? _startCount = null;

        public void StartDetection()
        {
            _startCount = GetCurrentCountAsync().GetAwaiter().GetResult();
        } //常にセンサーが起動しているため処理は不要？

        // Bravepiからカウント数を取得
        public int GetCountedBottles()
        {
            int endCount = GetCurrentCountAsync().GetAwaiter().GetResult();

            if (_startCount == null)
            {
                return 0;
            }

            int diff = endCount - _startCount.Value;
            Logger.Write($"startCount:{_startCount.Value} endCount:{endCount}");

            _startCount = null;

            return diff >= 0 ? diff : 0; //メインの処理はAPIの結果が得られるまで待機
        }

        // private async Task<int> GetCountedBottlesAsync() //async:非同期処理を含む
        // {
        //     try
        //     {
        //         client.DefaultRequestHeaders.Accept.Clear(); //HTTPリクエスト内の受信データ形式の設定をクリア
        //         client.DefaultRequestHeaders.Accept.Add(new System.Net.Http.Headers.MediaTypeWithQualityHeaderValue("application/json")); //json形式に設定
                
        //         HttpResponseMessage response = await client.GetAsync(SensorApiUrl); //awaitで呼び出し元の邪魔をせず，APIからの応答を待てる
        //         response.EnsureSuccessStatusCode(); 

        //         string jsonResponse = await response.Content.ReadAsStringAsync(); //応答(response)内の文字列をjsonResponseに非同期に格納
        //         var sensorData = JsonConvert.DeserializeObject<BravepiSensorData>(jsonResponse); //最初に定義したリスト形式に変換

        //         // カウント数の抽出ロジック(とりあえずデータの抽出のみ)
        //         if (sensorData != null && sensorData.Any() && sensorData[0].values != null && sensorData[0].values.Any())
        //         {
        //             return sensorData[0].values![0]!; 
        //         }
        //         return 0;
        //     }
        //     catch (Exception)
        //     {
        //         return 0;
        //     }
        // }
        private async Task<int> GetCurrentCountAsync() //async:非同期処理を含む
        {
            try
            {
                client.DefaultRequestHeaders.Accept.Clear(); //HTTPリクエスト内の受信データ形式の設定をクリア
                client.DefaultRequestHeaders.Accept.Add(new System.Net.Http.Headers.MediaTypeWithQualityHeaderValue("application/json")); //json形式に設定
                
                HttpResponseMessage response = await client.GetAsync(SensorApiUrl); //awaitで呼び出し元の邪魔をせず，APIからの応答を待てる
                response.EnsureSuccessStatusCode(); 

                string jsonResponse = await response.Content.ReadAsStringAsync(); //応答(response)内の文字列をjsonResponseに非同期に格納
                var sensorData = JsonConvert.DeserializeObject<BravepiSensorData>(jsonResponse); //最初に定義したリスト形式に変換

                // カウント数の抽出ロジック(とりあえずデータの抽出のみ)
                if (sensorData != null && sensorData.Any() && sensorData[0].count != null && sensorData[0].count.Any())
                {
                    return sensorData[0].count![0]!; 
                }
                return 0;
            }
            catch (Exception)
            {
                return 0;
            }
        }
    }

    // デモ・テスト用のセンサー制御クラス
    public class DemoSensorControl : ISensorControl
    {
        public void StartDetection()
        {
            Console.WriteLine("DEMO: センサー検知開始の呼び出しを確認");
        }

        // 常に固定のカウント数（例: 5本）を返します
        public int GetCountedBottles()
        {
            // 外部APIを呼ばずに固定値を返す
            return 5; 
        }
    }
}