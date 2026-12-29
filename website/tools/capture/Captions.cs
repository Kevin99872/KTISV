using System.Collections.Generic;

namespace KTISV.Capture
{
    /// <summary>
    /// 錄影用的語言,以及 Scripts.cs 裡每句字幕與章節標題的其他語言版本。
    /// 鍵是腳本裡的中文;中文與英文直接寫在腳本裡。提到按鈕時要跟該語言介面上的字一致。
    /// </summary>
    public static class Captions
    {
        /// <summary>網站與檔名用的代碼 → 介面語言、地區格式、說明字卡的字型。</summary>
        public static readonly Dictionary<string, (string Ui, string Culture, string Font)> Languages = new()
        {
            ["zh"] = ("zh-Hant", "zh-TW", "Microsoft JhengHei UI"),
            ["zh-hans"] = ("zh-Hans", "zh-CN", "Microsoft YaHei UI"),
            ["en"] = ("en", "en-US", "Segoe UI"),
            ["ja"] = ("ja", "ja-JP", "Yu Gothic UI"),
            ["ko"] = ("ko", "ko-KR", "Malgun Gothic"),
            ["es"] = ("es", "es-ES", "Segoe UI"),
        };

        /// <summary>一句字幕的所有語言。缺翻譯就直接失敗,不要錄出混到中文的影片。</summary>
        public static Dictionary<string, string> All(string zh, string en)
        {
            var (hans, ja, ko, es) = Table[zh];
            return new() { ["zh"] = zh, ["zh-hans"] = hans, ["en"] = en, ["ja"] = ja, ["ko"] = ko, ["es"] = es };
        }

        private static readonly Dictionary<string, (string Hans, string Ja, string Ko, string Es)> Table = new()
        {
            ["輸入歌名,按「搜尋 / 載入」"] =
                ("输入歌名,按“搜索 / 加载”", "曲名を入力して「検索 / 読み込み」を押す", "곡 제목을 입력하고 \"검색 / 불러오기\"를 누릅니다", "Escribe un título y pulsa Buscar / Cargar"),
            ["搜尋歌曲"] =
                ("搜索歌曲", "曲を検索", "곡 검색", "Buscar una canción"),
            ["點一首,載入完就會開始播放"] =
                ("点一首,加载完就会开始播放", "曲をクリック。読み込みが終わると再生が始まる", "곡을 누르면 불러온 뒤 바로 재생됩니다", "Haz clic en una: se carga y empieza a sonar"),
            ["載入並播放"] =
                ("加载并播放", "読み込んで再生", "불러와서 재생", "Cargar y reproducir"),
            ["歌詞會跟著播放位置捲動"] =
                ("歌词会跟着播放位置滚动", "歌詞は再生に合わせて流れる", "가사가 재생 위치에 맞춰 넘어갑니다", "La letra avanza con la canción"),
            ["歌詞同步"] =
                ("歌词同步", "歌詞の同期", "가사 맞춤", "Seguir la letra"),
            ["在「卡拉 OK」勾「剝離人聲」,只留伴奏"] =
                ("在“卡拉 OK”勾“剥离人声”,只留伴奏", "「カラオケ」で「ボーカルを消す」を選び、伴奏だけにする", "\"노래방\"에서 \"보컬 제거\"를 체크하면 반주만 남습니다", "En Karaoke, marca Quitar la voz para dejar solo la música"),
            ["剝離人聲"] =
                ("剥离人声", "ボーカルを消す", "보컬 제거", "Quitar la voz"),
            ["太高或太低,就用 ♭ / ♯ 換 key"] =
                ("太高或太低,就用 ♭ / ♯ 换 key", "高すぎ・低すぎは ♭ / ♯ でキーを変える", "너무 높거나 낮으면 ♭ / ♯로 키를 바꿉니다", "¿Muy alta o muy baja? Cambia el tono con ♭ / ♯"),
            ["升降 key"] =
                ("升降 key", "キー変更", "키 변경", "Cambiar el tono"),
            ["同一份混音分成兩路:你的耳機,和給 Discord 的虛擬麥克風"] =
                ("同一份混音分成两路:你的耳机,和给 Discord 的虚拟麦克风", "1 つのミックスを 2 か所へ:ヘッドホンと、Discord 用の仮想マイク", "하나의 믹스를 두 곳으로: 내 헤드폰과 Discord용 가상 마이크", "Una mezcla, dos salidas: tus auriculares y un micrófono virtual para Discord"),
            ["兩路輸出"] =
                ("两路输出", "2 つの出力", "두 갈래 출력", "Dos salidas"),
            ["「EQ 調整」裡,音樂和麥克風各有一組 EQ"] =
                ("“EQ 调整”里,音乐和麦克风各有一组 EQ", "「EQ」では、音楽とマイクを別々に調整できる", "\"EQ\"에서 음악과 마이크를 따로 조절합니다", "En Ecualizador hay un EQ para la música y otro para el micrófono"),
            ["EQ 調整"] =
                ("EQ 调整", "EQ 調整", "EQ 조절", "Ajustar el EQ"),
            ["語言、外觀和延遲,都在「其他設定」"] =
                ("语言、外观和延迟,都在“其他设置”", "言語、外観、遅延は「設定」にまとまっている", "언어, 모양, 지연은 모두 \"설정\"에 있습니다", "El idioma, la apariencia y la latencia están en Ajustes"),
            ["其他設定"] =
                ("其他设置", "設定", "설정", "Ajustes"),
            ["第一次開啟,精靈會帶你走完設定"] =
                ("第一次打开,向导会带你走完设置", "初回は、ウィザードが設定を順に案内する", "처음 열면 마법사가 설정을 안내합니다", "La primera vez, un asistente te guía por la configuración"),
            ["設定精靈"] =
                ("设置向导", "設定ウィザード", "설정 마법사", "Asistente"),
            ["先挑喜歡的外觀,改了立刻套用"] =
                ("先挑喜欢的外观,改了立刻应用", "好きな外観を選ぶ。変更はすぐに反映", "마음에 드는 모양을 고르면 바로 적용됩니다", "Elige una apariencia; se aplica al momento"),
            ["挑外觀"] =
                ("挑外观", "外観を選ぶ", "모양 고르기", "Elegir apariencia"),
            ["選唱歌用的麥克風,和自己聽的耳機"] =
                ("选唱歌用的麦克风,和自己听的耳机", "歌うマイクと、自分が聞くヘッドホンを選ぶ", "노래할 마이크와 내가 들을 헤드폰을 고릅니다", "Elige el micrófono para cantar y los auriculares para oírte"),
            ["選聲音裝置"] =
                ("选声音设备", "デバイスを選ぶ", "장치 고르기", "Elegir dispositivos"),
            ["要給 Discord 聽就按「安裝虛擬麥克風」,只自己唱可以跳過"] =
                ("要给 Discord 听就按“安装虚拟麦克风”,只自己唱可以跳过", "Discord で使うなら「仮想マイクをインストール」。一人で歌うだけなら不要", "Discord에서 쓰려면 \"가상 마이크 설치\"를 누르고, 혼자 부르면 건너뜁니다", "Para Discord, pulsa Instalar micrófono virtual. Si cantas a solas, sáltalo"),
            ["安裝虛擬麥克風"] =
                ("安装虚拟麦克风", "仮想マイクを入れる", "가상 마이크 설치", "Instalar el mic virtual"),
            ["Windows 詢問權限時按「是」,USB 裝置會斷線一兩秒"] =
                ("Windows 询问权限时按“是”,USB 设备会断线一两秒", "Windows の確認で「はい」を押す。USB 機器は 1〜2 秒切断される", "Windows가 권한을 물으면 \"예\"를 누릅니다. USB 장치가 1~2초 끊깁니다", "Pulsa Sí cuando Windows pregunte. El USB se corta uno o dos segundos"),
            ["同意權限"] =
                ("同意权限", "権限を許可", "권한 허용", "Dar permiso"),
            ["要不要在歌詞下方顯示影片,在這裡決定"] =
                ("要不要在歌词下方显示视频,在这里决定", "歌詞の下に動画を出すかどうかは、ここで決める", "가사 아래에 동영상을 표시할지 여기서 정합니다", "Decide aquí si quieres ver el vídeo bajo la letra"),
            ["YouTube 播放"] =
                ("YouTube 播放", "YouTube 再生", "YouTube 재생", "YouTube"),
            ["最後確認一次,按完就可以開唱"] =
                ("最后确认一次,按完就可以开唱", "最後に確認したら、もう歌える", "마지막으로 확인하면 노래할 준비가 끝납니다", "Revisa el resumen y ya puedes cantar"),
            ["完成"] =
                ("完成", "完了", "완료", "Listo"),
            ["還沒搜尋時,清單列出本機留存的歌,點一下就能載入"] =
                ("还没搜索时,列表列出本地保存的歌,点一下就能加载", "検索する前は、この PC に保存した曲が並ぶ。クリックで読み込み", "검색하기 전에는 이 컴퓨터에 저장된 곡이 나옵니다", "Antes de buscar, se listan las canciones guardadas en este equipo"),
            ["本機的歌"] =
                ("本地的歌", "保存済みの曲", "저장된 곡", "Canciones guardadas"),
            ["用關鍵字搜尋"] =
                ("用关键词搜索", "キーワードで検索", "검색어로 찾기", "Buscar por título"),
            ["按「＋ 歌單」,把想唱的排進去"] =
                ("按“＋ 歌单”,把想唱的排进去", "「＋ プレイリスト」を押して、歌いたい曲を並べる", "\"＋ 재생목록\"을 눌러 부를 곡을 줄 세웁니다", "Pulsa ＋ Lista para preparar las que quieras cantar"),
            ["加入歌單"] =
                ("加入歌单", "リストに追加", "재생목록에 추가", "Añadir a la lista"),
            ["也可以直接貼上 YouTube 網址"] =
                ("也可以直接粘贴 YouTube 网址", "YouTube の URL を貼り付けてもよい", "YouTube 주소를 바로 붙여 넣어도 됩니다", "También puedes pegar un enlace de YouTube"),
            ["貼上網址"] =
                ("粘贴网址", "URL を貼り付け", "주소 붙여넣기", "Pegar un enlace"),
            ["載入完會自動播放(影片縮短了等待時間)"] =
                ("加载完会自动播放(视频缩短了等待时间)", "読み込みが終わると自動で再生(動画では待ち時間を短縮)", "불러오면 자동으로 재생됩니다(영상에서는 대기 시간을 줄였습니다)", "Suena sola al cargar (aquí se acortó la espera)"),
            ["歌詞會自動捲動,字級可以放大"] =
                ("歌词会自动滚动,字号可以放大", "歌詞は自動で流れ、文字も大きくできる", "가사는 자동으로 넘어가고 글자도 키울 수 있습니다", "La letra avanza sola y puedes agrandarla"),
            ["歌詞捲動"] =
                ("歌词滚动", "歌詞の表示", "가사 넘기기", "Letra en movimiento"),
            ["按 ▶ 播歌單裡的歌,播完自動接下一首"] =
                ("按 ▶ 播歌单里的歌,播完自动接下一首", "▶ でリストの曲を再生。終わると次の曲へ進む", "▶를 누르면 재생목록을 재생하고, 끝나면 다음 곡이 이어집니다", "Pulsa ▶ para reproducir la lista; la siguiente empieza sola"),
            ["播放歌單"] =
                ("播放歌单", "リストを再生", "재생목록 재생", "Reproducir la lista"),
            ["勾「剝離人聲」,只留下伴奏"] =
                ("勾“剥离人声”,只留下伴奏", "「ボーカルを消す」にチェックを入れ、伴奏だけにする", "\"보컬 제거\"를 체크하면 반주만 남습니다", "Marca Quitar la voz para dejar solo la música"),
            ["預設是即時分離,邊播邊處理"] =
                ("默认是实时分离,边播边处理", "既定はリアルタイム分離。再生しながら処理する", "기본값은 실시간 분리로, 재생하면서 처리합니다", "Por defecto se separa en directo, mientras suena"),
            ["選分離引擎"] =
                ("选分离引擎", "分離エンジンを選ぶ", "분리 엔진 고르기", "Elegir el motor"),
            ["想要更乾淨,可以改選離線處理,但要先跑完整首"] =
                ("想要更干净,可以改选离线处理,但要先跑完整首", "もっときれいにするならオフライン処理。先に曲全体を処理する", "더 깨끗하게 하려면 오프라인 처리를 고르되, 곡 전체를 먼저 처리합니다", "Los motores sin conexión limpian mejor, pero antes procesan toda la canción"),
            ["展開「進階調整」,把鼓和貝斯找回來"] =
                ("展开“高级调整”,把鼓和贝斯找回来", "「詳細設定」を開き、ドラムとベースを戻す", "\"고급 설정\"을 열어 드럼과 베이스를 되살립니다", "Abre Avanzado para recuperar la batería y el bajo"),
            ["保留低頻與高頻"] =
                ("保留低频与高频", "低音と高音を残す", "저음과 고음 유지", "Conservar graves y agudos"),
            ["貝斯變薄?「保留低頻」往右拉"] =
                ("贝斯变薄?“保留低频”往右拉", "ベースが薄い?「低音を残す」を右へ", "베이스가 얇다면 \"저음 유지\"를 오른쪽으로", "¿Poco bajo? Lleva Conservar graves a la derecha"),
            ["鈸不夠亮?「保留高頻」往左拉"] =
                ("钹不够亮?“保留高频”往左拉", "シンバルが暗い?「高音を残す」を左へ", "심벌이 어둡다면 \"고음 유지\"를 왼쪽으로", "¿Platos apagados? Lleva Conservar agudos a la izquierda"),
            ["唱不上去,按 ♭ 降 key,一次半音"] =
                ("唱不上去,按 ♭ 降 key,一次半音", "高くて歌えないときは ♭ で半音ずつ下げる", "너무 높으면 ♭를 눌러 반음씩 내립니다", "¿Muy alta? Pulsa ♭ para bajar un semitono"),
            ["只動音樂:速度不變,你的聲音也不變"] =
                ("只动音乐:速度不变,你的声音也不变", "変わるのは音楽だけ。テンポも自分の声もそのまま", "음악만 바뀌고 속도와 내 목소리는 그대로입니다", "Solo cambia la música: ni la velocidad ni tu voz"),
            ["按「原調」就回到原本的 key"] =
                ("按“原调”就回到原本的 key", "「原曲キー」を押すと元に戻る", "\"원래 키\"를 누르면 되돌아갑니다", "Pulsa Original para volver al tono de siempre"),
            ["回到原調"] =
                ("回到原调", "原曲キーに戻す", "원래 키로", "Volver al original"),
            ["KTISV 的「虛擬麥克風」選 KTISV Virtual Mic"] =
                ("KTISV 的“虚拟麦克风”选 KTISV Virtual Mic", "KTISV の「仮想マイク」で KTISV Virtual Mic を選ぶ", "KTISV의 \"가상 마이크\"에서 KTISV Virtual Mic을 고릅니다", "En KTISV, elige KTISV Virtual Mic como micrófono virtual"),
            ["選虛擬麥克風"] =
                ("选虚拟麦克风", "仮想マイクを選ぶ", "가상 마이크 고르기", "Elegir el mic virtual"),
            ["底下的電平表會動,就代表聲音送出去了"] =
                ("底下的电平表会动,就代表声音送出去了", "下のメーターが動けば、音が送られている", "아래 미터가 움직이면 소리가 나가고 있는 것입니다", "Si el medidor de abajo se mueve, el sonido está saliendo"),
            ["看電平表"] =
                ("看电平表", "メーターを見る", "미터 보기", "Mirar el medidor"),
            ["KTISV 開著時,Discord 的輸入裝置也選 KTISV Virtual Mic"] =
                ("KTISV 开着时,Discord 的输入设备也选 KTISV Virtual Mic", "KTISV を開いたまま、Discord の入力デバイスも KTISV Virtual Mic にする", "KTISV를 켠 채로 Discord의 입력 장치도 KTISV Virtual Mic으로 고릅니다", "Con KTISV abierto, elige KTISV Virtual Mic como entrada en Discord"),
            ["設定 Discord"] =
                ("设置 Discord", "Discord の設定", "Discord 설정", "Configurar Discord"),
            ["再關掉回音消除和雜訊抑制,否則歌會被當成噪音削掉"] =
                ("再关掉回声消除和噪音抑制,否则歌会被当成噪音削掉", "エコー除去とノイズ抑制はオフに。音楽が削られてしまう", "반향 제거와 잡음 제거도 끕니다. 켜 두면 음악이 잘립니다", "Desactiva la cancelación de eco y la supresión de ruido, o cortarán la música"),
            ["對方說歌聲沒對上拍子?展開「對時」"] =
                ("对方说歌声没对上拍子?展开“对时”", "歌がずれると言われたら、同期の欄を開く", "목소리가 박자와 안 맞는다면 싱크 항목을 엽니다", "¿Dicen que vas a destiempo? Abre la sección de sincronía"),
            ["套用建議起點"] =
                ("应用建议起点", "推奨値を使う", "추천값 사용", "Usar valor sugerido"),
            ["按「套用建議起點」"] =
                ("按“应用建议起点”", "「推奨値を使う」を押す", "\"추천값 사용\"을 누릅니다", "Pulsa Usar valor sugerido"),
            ["還差一點,就拉滑桿微調"] =
                ("还差一点,就拉滑块微调", "まだ少しずれるなら、スライダーで微調整", "조금 더 맞춰야 하면 슬라이더로 미세 조정합니다", "¿Falta un poco? Afina con el control deslizante"),
            ["微調對時"] =
                ("微调对时", "同期を微調整", "싱크 미세 조정", "Afinar la sincronía"),
            ["按「儲存設定」,下次開啟就會記得"] =
                ("按“保存设置”,下次打开就会记得", "「設定を保存」を押すと、次回も同じ設定で始まる", "\"설정 저장\"을 누르면 다음에도 그대로입니다", "Pulsa Guardar ajustes para conservarlo la próxima vez"),
            ["儲存設定"] =
                ("保存设置", "設定を保存", "설정 저장", "Guardar ajustes"),
            ["上面這組管音樂,下面那組管麥克風,互不影響"] =
                ("上面这组管音乐,下面那组管麦克风,互不影响", "上は音楽、下はマイク。互いに影響しない", "위는 음악, 아래는 마이크용이며 서로 영향을 주지 않습니다", "Arriba, el EQ de la música; abajo, el del micrófono"),
            ["兩組 EQ"] =
                ("两组 EQ", "2 組の EQ", "두 개의 EQ", "Dos ecualizadores"),
            ["先按「微笑曲線」,套一條現成的"] =
                ("先按“微笑曲线”,套一条现成的", "まず「ドンシャリ」を押して、プリセットを使う", "먼저 \"스마일 커브\"를 눌러 프리셋을 적용합니다", "Empieza con un preajuste: pulsa Sonrisa"),
            ["套用預設曲線"] =
                ("应用预设曲线", "プリセットを使う", "프리셋 적용", "Usar un preajuste"),
            ["上下拖推桿微調,曲線會跟著變"] =
                ("上下拖推子微调,曲线会跟着变", "フェーダーを上下に動かすと、カーブも変わる", "페이더를 위아래로 움직이면 곡선도 바뀝니다", "Mueve un control y la curva lo sigue"),
            ["拖動推桿"] =
                ("拖动推子", "フェーダーを動かす", "페이더 조절", "Mover un control"),
            ["麥克風那組可以套「人聲」,咬字會更清楚"] =
                ("麦克风那组可以套“人声”,咬字会更清楚", "マイクには「ボーカル」を使うと、言葉がはっきりする", "마이크에는 \"보컬\"을 적용하면 발음이 또렷해집니다", "En el micrófono, Voz hace que se entienda mejor"),
            ["麥克風 EQ"] =
                ("麦克风 EQ", "マイクの EQ", "마이크 EQ", "EQ del micrófono"),
            ["回音在「卡拉 OK」的麥克風欄,勾起來就有"] =
                ("回声在“卡拉 OK”的麦克风栏,勾起来就有", "エコーは「カラオケ」のマイク欄にある。チェックで有効", "에코는 \"노래방\"의 마이크 칸에서 체크하면 켜집니다", "El eco está en Karaoke, en Micrófono. Márcalo para activarlo"),
            ["開啟回音"] =
                ("打开回声", "エコーをオンにする", "에코 켜기", "Activar el eco"),
            ["「回音量」是混進去多少,「回音時間」是間隔多久"] =
                ("“回声量”是混进去多少,“回声时间”是间隔多久", "「エコー量」は混ぜる量、「エコーの間隔」は間の長さ", "\"에코 양\"은 섞는 정도, \"에코 간격\"은 반복 사이의 시간입니다", "Nivel de eco es cuánto se oye; Tiempo, la separación"),
            ["調整回音"] =
                ("调整回声", "エコーを調整", "에코 조절", "Ajustar el eco"),
            ["先看「耳返延遲」:超過 30 ms 唱起來會卡卡的"] =
                ("先看“耳返延迟”:超过 30 ms 唱起来会卡卡的", "まず「モニター遅延」を確認。30 ms を超えると歌いにくい", "먼저 \"모니터 지연\"을 봅니다. 30 ms가 넘으면 노래하기 불편합니다", "Mira la Latencia de monitor: con más de 30 ms cuesta cantar"),
            ["看目前延遲"] =
                ("看当前延迟", "遅延を確認", "지연 확인", "Ver la latencia"),
            ["往下捲到「低延遲」,勾「WASAPI 獨佔模式」"] =
                ("往下滚动到“低延迟”,勾“WASAPI 独占模式”", "「低遅延」までスクロールし、「WASAPI 排他モード」にチェック", "\"저지연\"으로 내려가 \"WASAPI 독점 모드\"를 체크합니다", "Baja hasta Baja latencia y marca Modo exclusivo WASAPI"),
            ["獨佔模式"] =
                ("独占模式", "排他モード", "독점 모드", "Modo exclusivo"),
            ["這台示範電腦從 51.5 ms 降到 13.2 ms"] =
                ("这台示范电脑从 51.5 ms 降到 13.2 ms", "このデモ環境では 51.5 ms から 13.2 ms に下がる", "이 시연 환경에서는 51.5 ms에서 13.2 ms로 줄어듭니다", "En esta demo baja de 51,5 ms a 13,2 ms"),
            ["代價:其他程式會沒聲音,包括 Discord 對方的語音"] =
                ("代价:其他程序会没声音,包括 Discord 对方的语音", "ただし、Discord の相手の声を含め、ほかのアプリは無音になる", "대신 Discord 상대의 음성을 포함해 다른 프로그램은 소리가 나지 않습니다", "A cambio, los demás programas callan, incluidas las voces de Discord"),
            ["緩衝越小延遲越低,但太小會掉幀、爆音"] =
                ("缓冲越小延迟越低,但太小会掉帧、爆音", "バッファは小さいほど低遅延。小さすぎると音が途切れる", "버퍼가 작을수록 지연이 줄지만 너무 작으면 소리가 튑니다", "Un búfer menor baja la latencia, pero demasiado pequeño chasquea"),
            ["緩衝大小"] =
                ("缓冲大小", "バッファサイズ", "버퍼 크기", "Tamaño del búfer"),
            ["不確定就按「開始自動調校」,約半分鐘(這裡縮短了)"] =
                ("不确定就按“开始自动调校”,约半分钟(这里缩短了)", "迷ったら「自動調整を開始」。30 秒ほど(ここでは短縮)", "잘 모르겠으면 \"자동 조정 시작\"을 누릅니다. 약 30초 걸립니다(영상에서는 줄임)", "¿Dudas? Pulsa Iniciar ajuste automático. Tarda medio minuto (aquí, menos)"),
            ["自動調校"] =
                ("自动调校", "自動調整", "자동 조정", "Ajuste automático"),
            ["獨佔和緩衝會自動記住"] =
                ("独占和缓冲会自动记住", "排他モードとバッファは自動で保存される", "독점 모드와 버퍼는 자동으로 저장됩니다", "El modo exclusivo y el búfer se recuerdan solos"),
            ["其他調整要按「儲存目前設定」,下次才會載回"] =
                ("其他调整要按“保存当前设置”,下次才会载回", "ほかの調整は「現在の設定を保存」を押すと次回も使える", "다른 조정은 \"현재 설정 저장\"을 눌러야 다음에도 불러옵니다", "Para lo demás, pulsa Guardar ajustes actuales"),
        };
    }
}
