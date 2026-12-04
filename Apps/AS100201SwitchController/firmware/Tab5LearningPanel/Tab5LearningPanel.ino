// AS100-201 のタッチパネル(M5Stack Tab5、ESP32-P4、5 インチ 1280×720)。版 6 から学習モード・通常モードの両方で使う
// 仕様: specs/AS100201SwitchController/SPEC_調整操作の記録.md
//
// 版 1(2026-11-13): 横置き・仮レイアウト。実物で見て直す前提。
//   - 1 画面目: 着磁・減磁・ノズル P/R・スペーサー P/R の 6 操作と、完了・取消
//   - 2 画面目: 減磁(しっかり / ちょんちょん)、ノズル(程度を選んでから方向を押すと確定。程度は「普通」が選ばれた状態で開く)、
//     スペーサー(上げる / 下げる)。どれも「戻る」で 1 画面目に戻れる(何も送らない)
//   - 取消: 確認「直前の○○を取り消しますか」→ はい で UNDO を送る
//   - 2 画面目の選択と取消の確認はパネルの中で完結させ、確定した 1 行だけを PC に送る
//   - 2026-11-13 追記: 「PC と切れました」は USB の未接続が 1.5 秒続いたときだけ出す(一瞬の揺れで出ていたため)。
//
// 版 2(2026-11-13、SPEC_調整操作の記録.md「Wi-Fi・バッテリーへの変更」): USB と Wi-Fi の両方でつながる・電池・画面を暗くする
//   - Tab5 が Wi-Fi の親機になり(WIFI_SSID、PANEL_IP)、PANEL_PORT で PC からの TCP 接続を待つ。PC は専用の USB Wi-Fi 子機でつなぐ
//   - PC の確認(PING)が最後に届いた道(USB / Wi-Fi)を「今の道」にし、定期応答・操作の行・電池残量はその道にだけ送る
//     (同じ操作が 2 本で二重に記録されないため)。両方つながっていれば PC が USB を選ぶ。今の道が切れたら PC がもう一方へ移る
//   - 電池残量を画面の上に出し、30 秒ごとと PC の確認に答えた直後に BATT: を送る
//   - 60 秒触らなければ画面を暗くする。暗いときの最初のタッチは明るくするだけで、ボタンとしては受け付けない
//
// 版 3(2026-11-13、人の指示。レイアウトは仮で、実物で変える前提)
//   - ノズルは程度を選ばず、方向だけ(押し込む → 近づける、外に出す → 離す)。ACT:NOZZLE:<P|R>:<IN|OUT>
//   - スペーサーは 上げる / 下げる のあとに、厚さ(箱の表示。SPACER_THICKNESSES)を選ぶページ、
//     表示との差(μm、-3〜+3 か「測っていない」)を選ぶページを出し、差を押すと記録する。
//     ACT:SPACER:<P|R>:<UP|DOWN>:<厚さ 例 0.450>:<差 例 +2 / -1 / 0 / NA>
//   - パネルに触れたら(1 画面目で 2 画面目のあるボタンを押した・暗い画面に触れた)HOLD を送る。
//     PC は測定中なら LOGGER を止める(人が次の行動を決めた所までを学習データにするため)。HOLD は返事を待たない
//
// 版 4(2026-11-13、人の指示): 選び終わるまで測定できないようにする
//   - 2 画面目以降(操作を選んでいる途中)に入ったら SELECT、1 画面目に戻ったら HOME を送る。PC は SELECT の間、
//     READY LED を消し PC_go / CR_go / F8 を受け付けない(sw4 は受け付ける)。PC の確認(PING)に答えた直後にも送り直す
//     (つなぎ直し・パネルの再起動で、PC が選択中のまま止まらないように)
//   - 2026-11-17 追記(PC とのやり取りは変えないので版は 4 のまま):
//     PC が USB を開いたときなどに本体(ESP32-P4)が再起動すると、PC と Wi-Fi で通じなくなっていた。
//     原因は PC の子機が親機のやり直しに気づかず古いつながりに留まることで、PC のアプリが子機をつなぎ直して直した。
//     その前に、無線用チップ ESP32-C6 が前の状態のまま残ることを疑って、起動のたびに Wi-Fi を始める前に
//     C6 の電源を入れ直す処理(wifiChipPowerCycle)を入れた。害はないので残している。
//     あわせて、USB の確認に答えたあと切り分け用の DIAG_WIFI: を送る(PC は知らない行としてログに残すだけ)。
//   - 2026-11-19 追記(やり取りは変えないので版 4 のまま): PC の子機がいきなり抜けると、切れたという知らせ(TCP の FIN / RST)が
//     届かず、送った行は TCP の送信バッファに溜まるだけなので、「Wi-Fi でつながっています」を出し続けていた。
//     受けた TCP 接続に keepalive を付け(PC から何も届かない時間が約 WIFI_KEEPALIVE_* 秒続いたら閉じる)、
//     あわせて子機が親機から離れた知らせ(AP_STADISCONNECTED)で親機につながる子機が 0 台になったら、すぐ閉じる。
//
// 版 5(2026-11-26、人の決定。SPEC_調整操作の記録.md「版 5 の変更」): 押し忘れの印と、測定の取消
//   - 1 画面目の右の列を 完了・取消・「測定中に動かした」の 3 段にする。「測定中に動かした」は切り替えで、入れると
//     次に確定する操作 1 件の行の後ろに :MOVED を付ける(着磁・減磁・ノズル・スペーサーのどれにも)。送れたら切れる
//   - PC が直前の記録(取消の対象)を LAST: で知らせる。取消の確認には、何が消えるか(測定なら「使わないにしますか」、
//     操作なら「取り消しますか」)を出す。取り消せるものが無ければ「はい」は押せない
//
// 版 6(2026-11-27、人の承認。SPEC_調整操作の記録.md「版 6 の変更」): Arduino のスイッチ箱をなくし、全部この Tab5 にまとめる
//   - 1 画面目: 発振器の 4 つ(PC 位相1・2、CR 位相1・2。押すと位相を出し直し、止まっていれば測り始める)と、
//     横長の「バルブを動かす」(測っていれば止めて保存し、操作の画面へ)。右の列は完了・取消
//   - 操作の画面: 着磁・減磁・ノズル P/R・スペーサー P/R と、戻る・「測定中に動かした」の印(版 5 の印はここへ移した)
//   - ノズルの画面(「P 側の立ち上がりを合わせています」): 発振器の 4 つ(合わせている側でない方は灰色で押せない)、
//     「P 側の立ち上がりを合わせた」・測り直す・戻る。測っている間に PC を押し直しても区切らない(PC が決める)
//   - 通常モード(PC が STATE:N で知らせる): 1 画面目に発振器の 4 つと「測定停止」だけ
//   - 触れても測定は止めない(HOLD をなくした)。測っている間とノズルの画面にいる間は画面を暗くしない
//   - 測っている位相のボタンには黄色の枠と「測定中」を出す(PC が STATE: で知らせる)。PC の処理中はボタンを押せない
//
// 版 7(2026-11-27、人の要望): 発振器のボタンの下に、位相(°)の代わりに電流(mA)と向き(上り ↑ / 下り ↓)を出す
//   - PC が STATE: の位相 4 つの所で、mA の 10 倍(符号付き)と向き U / D を送る(例 255U = +25.5mA の上り)。
//     換算(指令 5V = 30mA)と三角波の形は PC が持つ。パネルは届いた値をそのまま出すだけ。4 つとも同じ文字の大きさ
//   - 学習モードの 1 画面目の下の段を「バルブを動かす」と「測定停止」に分ける(測っている間だけ押せる。STOP を送り、1 画面目のまま)。
//     PC は位相を出し直さずに測っているとき、STATE: の測っている位相の所に M を送る
//   - 「測定中に動かした」を入れたら、操作の画面の題名と下の帯で、次に測定中にしてしまった操作を選ぶよう案内する
//
// 版 8(2026-12-01、人の要望。SPEC_調整操作の記録.md「版 8 の変更」): 立ち上がりの帰りを見る位相3 を足す
//   - 発振器のボタンを PC 位相1・2・3、CR 位相1・2・3 の 6 つにし、上の段に PC、次の段に CR の 3 つずつ並べる
//     (1 画面目・ノズルの画面・通常モード)。PHASE:PC3 / PHASE:CR3 を送り、STATE: の電流は 6 つになる
//   - 測っている間に発振器のボタンを押しても、PC は区切らずに位相だけ出し直す(1 画面目でも LOGGER の線が消えない。PC 側の変更)
//   - シリアル番号が入っていない間(PC が LAST:X: で知らせている間)はボタンを出さず、画面いっぱいに
//     「シリアル番号を入れてください」を出す(serialMissingShown)。番号が入ると 1 画面目に戻る
//     2026-12-01 午後の直し(やり取りは変えないので版は 12 のまま): 合わせる画面(ノズル・ちょんちょん)でも案内を出し、
//     案内を出す間はどの画面にいても 1 画面目に戻す(returnHomeWhileSerialMissing)。PC のアプリを開き直したとき
//     案内が出ず、「戻る」のあと抜けられなくなったため
//
// 版 9(2026-12-01、人の要望): ノズルの画面に「見ただけ」(ノズルは動かしていない)を足す
//   - 「合わせた」は動かしたという意味になる。確かめただけのときは「見ただけ」を押す(ACT:NOZZLE:P|R:CHECK)。
//     PC は「合わせた」と同じく測っていれば止めて保存し、操作の行(備考「見ただけ（動かしていない）」)を書く。1 画面目へ戻る
//   - ノズルの画面の下の段は「合わせた」「見ただけ」「測り直す」の 3 つ
//
// 版 10(2026-12-01、人の決定。SPEC_調整操作の記録.md「版 10 の変更」): 番号ごとに、最初にノズルの P 側・R 側を確かめる
//   - 学習モードの 1 画面目は、P 側・R 側の両方を確かめる(ノズルの画面で「合わせた」か「見ただけ」)までは
//     「ノズル P 側の確認」「ノズル R 側の確認」と取消だけ(nozzleGateShown)。両方済むと今までの 1 画面目になる
//   - 済んだかは PC が NOZZLECHECK:<P 0|1>:<R 0|1> で知らせる(番号を決めたとき・完了で 0:0 に戻る。届くまでは済んでいない)
//   - 確認の画面から入ったノズルの画面の「戻る」と、合わせ始めを断られたときは、確認の画面へ戻る
//   - 済んだあとは今までどおり(操作の画面のノズル P・R もそのまま。押し間違えたら「戻る」)
//
// 版 11(2026-12-01、人の要望と決定。SPEC_調整操作の記録.md「版 11 の変更」): ちょんちょんは波形を見ながら合わせる
//   - 減磁の画面で「ちょんちょん」を押すと、合わせ始め(ACT:DEMAG:TAP:START)を送り、ちょんちょんの画面(TAP)へ。
//     ノズルの画面と同じ形(発振器 6 つ・「ちょんちょんで合わせた」・「測り直す」・戻る)で、PC も CR も押せる。
//     「合わせた」(ACT:DEMAG:TAP:DONE)まで PC は区切らない(線が残る)。線が多くなったら「測り直す」。戻るは ACT:DEMAG:TAP:CANCEL
//   - 減磁(しっかり・ちょんちょん)はバルブを動かしたことになるので、PC がノズルの確認を最初からにする(NOZZLECHECK:0:0)。
//     パネルは 1 画面目に戻るとノズルの確認の画面を出す
//   - 2026-12-01(人の要望。SN207 の調整中): 着磁・スペーサーでも PC が確認を最初からにする(パネルは同じ動き。版は 12 のまま)
//
// 版 12(2026-12-01、人の要望): ちょんちょんの画面に DC のボタン(最大流量を見る)
//   - 発振器の右に「DC+5V」(PC の段。PHASE:DCP。+30mA 固定)と「DC-5V」(CR の段。PHASE:DCN。-30mA 固定)。
//     PC は WF1973 を振幅 0V・オフセット ±5V にする(位相のボタンを押せば三角波に戻る)。押し方・区切り方は位相のボタンと同じ
//   - STATE: の測っている位相の所に DCP / DCN が入ると、そのボタンに「測定中」の枠を出す
//
// 版 13(2026-12-01、人の要望と回答。SPEC_調整操作の記録.md「版 13 の変更」): 判定ボタン
//   - 1 画面目の下の段に「判定」(測っている間だけ押せる)。JUDGE を送ると、PC が測定を止めて xdt を保存し、WF1973 の出力も止めて、
//     その xdt で簡易判定する(Excel に転送しなくてよい。正式な判定は今までどおり結果の Excel)
//   - PC は結果を JUDGE:<PC 立ち上がり>;<PC 定格>;<CR 立ち上がり>;<CR 定格>;<PC の範囲>;<CR の範囲> で返す。項目は <O|X|N>|<文>
//     (O 合格・X 不合格・N 判定しない)。受けたら結果の画面(RESULT)を出し、「閉じる」で 1 画面目へ。PC には HOME と知らせる
//
// 版 14(2026-12-01、人の要望と決定。SPEC_調整操作の記録.md「版 14 の変更」): ノズルの確認(①)のあとに最大流量の確認(②)
//   - ①が両方済んで、PC が MAXFLOWCHECK:0 と知らせている間は、1 画面目の代わりに②を出す(maxFlowGateShown。画面の位置は HOME のまま)。
//     ちょんちょんの画面と同じ並び(発振器 6 つ・DC±5V・「確認した」・「測り直す」)で、右の列は取消だけ。PC → CR を線を消さずに測る
//   - 「確認した」(ACT:MAXFLOW:DONE)で PC が止めて保存し(WF1973 の出力も止める)、±30 mA の流量を読んで高い・合う・低いを
//     MAXFLOW:<PC>;<CR>;<合う範囲> で返す。項目は <H|M|L|N>|<文>。受けたら結果の画面(FLOW_RESULT)、「閉じる」で 1 画面目へ
//     (PC は先に MAXFLOWCHECK:1 を送るので、閉じると今までの 1 画面目)
//   - 判定・確認したは、測っている間に加えて、直前の記録が止めた測定(LAST:M)のときも押せる(人の要望「測定停止の波形も判定したい」)
//   - 2026-12-02 に①の画面に「減磁が要るとき」を足したが、人の意図と違ったので版 16 でなくした(下の「版 16」)
//
// 版 15(2026-12-01、人の決定と承認。SPEC_調整操作の記録.md「版 15 の変更」): スペーサーで外した厚さも残す
//   - 上げる / 下げる のあと、外した厚さ → 入れた厚さ の 2 ページ(並びは今までの厚さのページと同じ。タブの段の左の端に札
//     「外した」(黄色)「入れた」(白))。入れた厚さを選んだ時点で ACT:SPACER:<P|R>:<UP|DOWN>:<入れた厚さ>:<外した厚さ> を送る
//   - 表示との差(μm)のページはなくした(ミクロン単位の差は簡易に測れないため)。「戻る」は 1 つ前のページへ
//
// 版 16(2026-12-02、人の要望と選択。SPEC_調整操作の記録.md「版 16 の変更」): ノズルの画面に「合わせられない」
//   - ノズルを合わせてみたが合わなかった(減磁かスペーサーを変えないと合わない)ときに押す(ACT:NOZZLE:P|R:FAIL)。
//     PC は「合わせた」と同じく測っていれば止めて保存し、操作の行(備考「合わせられない」)を書く。ノズルの確認は済んだことにしない
//   - 押すと操作の画面へ進み、着磁・減磁・スペーサーから次の操作を選ぶ(記録すると PC が①②を最初からにする。今までどおり)。
//     減磁かスペーサーかを決めつけないため、ボタンの言葉は起きたことだけ(人の選択)
//   - ノズルの画面の下の段は「合わせた」「見ただけ」「合わせられない」「測り直す」の 4 つ
//   - 12-02 に①の画面に足した「減磁が要るとき」はなくした(ノズルを合わせてみてから決めるので、入り口を 1 つにする)
//
// 版 17(2026-12-02、人の要望。SPEC_調整操作の記録.md「版 17 の変更」): ちょんちょんの画面にも「合わせられない」
//   - ちょんちょんで合わせてみたが、波形を見てスペーサーなどを変えないと合わないと分かったときに押す(ACT:DEMAG:TAP:FAIL)。
//     PC は「合わせた」と同じく測っていれば止めて保存し、減磁(ちょんちょん)の行(備考「合わせられない」)を書く。
//     ちょんちょんはしたので、ノズルの確認(①②)は「合わせた」と同じく最初からになる
//   - 押すと操作の画面へ進み、次の操作を選ぶ。台帳で「合わせられない → 次の操作」が原因と結果として並ぶ(人の意図)
//   - ちょんちょんの画面の下の段は「ちょんちょんで合わせた」「合わせられない」「測り直す」の 3 つ(同じ幅)
//   - 2026-12-02 追記(やり取りは変えないので版 17 のまま。人の指摘「外す・入れるの文字が小さく気づきにくい」):
//     スペーサーの厚さの 2 ページを見分けやすくした。厚さのボタン・札の色をページで変え(外した: 黄土色、入れた: 青)、
//     右の列の上に大きな案内(drawSpacerPickGuide)を出す。「戻る」はその下に縮めた
//
// 版 18(2026-12-02、人の要望と選択。SPEC_調整操作の記録.md「版 18 の変更」): 一時停止
//   - 話しかけられたりして作業が止まるとき用。学習モードの上の帯(電池の表示と接続の表示の間)に「一時停止」。
//     番号が無いときの案内の画面を除く全部の画面に出す
//   - 押すと PAUSE を送る。PC は測っていれば止めて保存し(停止のきっかけ「一時停止」)、WF1973 の出力も止める。
//     台帳にほかの行は書かず、画面・合わせている途中・①②は変えない。再開は発振器のボタン
//
// 版 19(2026-12-02、人の相談と選択。SPEC_調整操作の記録.md「版 19 の変更」): 手順外の手直しの区切り
//   - 作業者の手順に無い大きな手直し(SN208)は中身を記録せず、始めと終わりだけを残す
//   - 操作の画面の下の段に横長の「手順外の手直しを始める」(ACT:REWORK:START)。押すと 1 画面目へ
//   - 手直し中(PC が REWORK:1 で知らせる)は、1 画面目の上に帯「手直し中（手順外）」を出し、「バルブを動かす」の所を
//     「手直しを終えた」(ACT:REWORK:DONE)にし、完了を押せなくする。①②の確認の画面は出さない
//   - 終えたら PC が①②を最初からにするので、ノズルの確認の画面になる
//
// 版 20(2026-12-03、人の決定「測定を簡易的ではあるがやる事にした。押す回数が増えても問題ない」): 表示との差のページを戻した
//   - 外した厚さ → 入れた厚さ → 表示との差(μm、-3〜+3 か「測っていない」)。差のページは版 3〜14 と同じ並び(人の指示)。
//     差を押した時点で ACT:SPACER:<P|R>:<UP|DOWN>:<入れた厚さ>:<外した厚さ>:<差 例 +2 / -1 / 0 / NA> を送る
//   - 差は入れた厚さ(いま入れたスペーサー)の差。「戻る」は 1 つ前のページへ(差 → 入れた厚さ → 外した厚さ → 向き)
//   - 2026-12-03 追記(やり取りは変えないので版 20 のまま。人の指摘: SN208 で「下げる」を選んだのに 0.440 → 0.450 と厚い方を
//     入れてしまい、台帳にも食い違った行が残った): 向きと厚さが合わないときは差のページへ進まず、警告の画面(SPACER_WARN)を出す。
//     上げる = 入れた方が厚い、下げる = 入れた方が薄い(P 側・R 側とも。調整手順.md、台帳の今までの行)。同じ厚さも食い違い。
//     警告の画面は「向きを〇〇に直す」(厚さが違うときだけ)・「外した厚さから選び直す」・「入れた厚さを選び直す」。
//     このまま記録するボタンは置かない(人の選択「止めて選び直し」。食い違った行を台帳に残さない)
//   - 2026-12-03 追記(人の写真と指示。版 20 のまま): 警告の画面のボタンの文字がはみ出したので、ボタンの文字は一番長い行が
//     幅に収まるまで小さくする(drawButton)。厚さのページの札・案内・警告の画面の「外した・入れた」を「外す・入れる」に
//     (Tab5 の画面だけ。台帳の列名「外した厚さ」と PC のログはそのまま。人の選択)
//
// 版 21(2026-12-03、人の案と回答。SPEC_調整操作の記録.md「版 21 の変更」): 最大流量の確認(②)を見やすく
//   - 人の気づき「最大流量の確認では PC も CR も位相2 しかほとんど使わない」。②のボタンは PC の位相2 と CR の位相2 の 2 つだけ
//     (位相1・3・DC±5V はなくした)。押し方・測り方(線を消さずに PC → CR、早送り)は今までどおり
//   - PC が測っている間に各側の ±30 mA の流量を読み、MAXFLOWLIVE:<PC>;<CR> で知らせる。読めた側のボタンは「済み」にして
//     値と高い・合う・低いを出し(合うは緑、高い・低いは黄土色)、押せなくする。流量なしは済みにせず知らせだけ出す
//   - 「最大流量を確認した」は両方済んでから押せる。新しい測定を始めると(測り直す・一時停止のあとの再開など)両方とも未測定に戻る
//
// 版 22(2026-12-03、人の指摘「入れたではスペーサの +3 とかを選べたが外すでは選べなかった」と選択。SPEC_調整操作の記録.md「版 22 の変更」):
//   - 外す厚さのあとにも表示との差のページ(入れる方と同じ並び。色は外す方の黄土色)。順番は
//     向き → 外す厚さ → 外す差 → 入れる厚さ → 入れる差(人の選択「それぞれの後すぐ」)。入れる差を押した時点で
//     ACT:SPACER:<P|R>:<UP|DOWN>:<入れた厚さ>:<外した厚さ>:<入れた差>:<外した差> を送る(差は +2 / -1 / 0 / NA)
//   - 「戻る」は 1 つ前のページへ(入れる差 → 入れる厚さ → 外す差 → 外す厚さ → 向き)。向きと厚さの警告は入れる厚さを押した時点のまま。
//     警告の「外す厚さから選び直す」は外す厚さのページへ(外す差も選び直す)
//   - PC は外した差を台帳の新しい列「外した厚さの差」に書く(入れた差は今までどおり「程度」)
//
// 版 23(2026-12-03、人の提案と選択。SPEC_調整操作の記録.md「版 23 の変更」): 完了は判定が合格になってから
//   - PC は最後の調整操作のあとの判定を合わせ、4 項目(PC・CR × 立ち上がり・定格)がすべて〇かを JUDGEOK:<0|1>:<そろっていない項目> で知らせる
//   - 0 のあいだ、1 画面目の完了ボタンは「完了」の下に「判定 未」。押すと確認の画面(DONE_CONFIRM)で、そろっていない項目を出す。
//     「それでも完了する」は DONE:FORCE を送る(PC は台帳の完了の行の備考に残す)。「戻る」は何も送らず 1 画面目へ
//   - 1 のときは今までどおり DONE。手直し中は今までどおり完了を押せない
//   - 「バルブを動かす」→「再調整」の改名とスペーサーの厚さの絞り込み(どちらも 2026-12-03、画面だけ)もこの版で書き込む
//
// 版 24(2026-12-03、人の要望と選択。SPEC_調整操作の記録.md「版 24 の変更」): 再調整の画面(操作の画面)に「測り直す」
//   - 右の列を「戻る」「測り直す」「測定中に動かした」の 3 つにする。「測り直す」は REMEASURE:OPS を送って 1 画面目へ
//   - PC は再調整で止める前に出していた位相で発振器を出し直して測り始める(「戻る」と発振器のボタンを続けて押すのと同じ)
//   - 断られたら(止める前の位相が分からない・番号が無いなど)1 画面目のまま理由を出す(発振器のボタンで測り始められる)
//   - 2026-12-03 追記(人の要望と選択。やり取りは変えないので版 24 のまま。SPEC_調整操作の記録.md「①のあとに位置再確認か②かを選ぶ」):
//     ①で P 側・R 側の両方が済んでも、自動で②へ進まない。①の画面のまま、済んだ側のボタンは「ノズル位置再確認」
//     (押すとその側のノズルの画面へ。今までどおり ACT:NOZZLE:<P|R>:START)にし、下の段に「最大流量の確認へ進む」を出す。
//     押したら②(flowGateChosen。パネルだけが覚える。①が最初からになったら下ろす)。位置再確認のノズルの画面の「戻る」は①へ
//   - 2026-12-04 追記(人の要望。版 24 のまま): 「シリアル番号を入れてください」を出している間に画面に触れたら、FOCUS:SERIAL を送る。
//     PC はアプリの画面を前に出し、番号の欄に入力先を移す(アプリが LOGGER などの後ろにいて、マウスで前に出す手間があったため)。
//     この行を知らない古いアプリは異常ログに残すだけ、古いスケッチは送らないだけで、どの組み合わせでも困らないので版は変えない
//
// 版 26(2026-12-04、人の要望と選択。SPEC_調整操作の記録.md「版 26 の変更」。SN169): 判定の結果の画面に「波形がおかしい」
//   - 判定は〇でも、人が見て波形がおかしい(コイルがアーマチュアに当たり流量が途中で折れ曲がるなど)とき。右の列の下に置く
//   - 押すと選ぶ画面(WAVE_BAD): 上の段で側(PC / CR / 両方)、下の段で学習に使えない値(最大流量・立ち上がり・どちらも)。
//     側を選ぶまで下の段は押せない。下の段を押すと ACT:WAVEBAD:<側>:<値> を送り、1 画面目(手直し中)へ。「戻る」は結果の画面へ
//   - PC は波形異常の行と手順外の手直し(始め)を書く。取消は 1 回で 2 行とも。手直し中は「波形がおかしい」を押せない
//   - 2026-12-04 追記(人の要望と選択。やり取りは変えないので版 26 のまま。SPEC_調整操作の記録.md「①②を飛ばして③へ」):
//     ①②の画面の右上の流れの表示の「③ 操作を選ぶ」の枠を押せるようにした(白い縁)。押すと確かめの画面(SKIP_CONFIRM)、
//     「はい、③へ進む」で①②を飛ばして 1 画面目へ(gatesSkipped。PC には送らず、台帳にも残さない)。印は次の操作の記録・
//     手直しを終えた・①が最初からになった・番号が無くなった・番号を入れ直した(取消のあとでなく LAST: が空になった)ときに下ろす
//
// 版 27(2026-12-04、人の提案と選択・承認。SPEC_調整操作の記録.md「版 27 の変更」): シリアル番号を Tab5 の数字の画面で入れる
//   - 「シリアル番号を入れてください」の画面に触れると(暗いときの最初の触れでも)、数字の画面(電卓の並び 7 8 9 / 4 5 6 / 1 2 3 /
//     消す 0 全部消す。5 桁まで)を出す。右の列の上に打った数字「SN 163」、「決定」(何か打つまで押せない)、「戻る」(案内の画面へ)
//   - 「決定」で SERIAL:<打った数字> を送る。PC は PC の画面の「決定」と同じ決まりで番号にする。新しい番号なら ACK、
//     前に記録がある番号なら SERIALASK:<番号>:<今までの記録の文> を返すので、確かめの画面(「はい、続きにする」で
//     SERIAL:<数字>:CONTINUE を送る。「いいえ、入れ直す」は送らずに数字の画面へ)を出す。断られたら(NAK)数字の画面のまま理由を出す
//   - 番号が入ると(LAST: が番号なしでなくなると)今までどおり 1 画面目へ。数字の画面・確かめの画面の間も PC で入れれば同じ
//   - 案内に触れても FOCUS:SERIAL を送らない(アプリを前に出す動きはやめた。人の選択)。決めたあと PC は LOGGER を前に出す
//   - 打った数字は番号が入るまで覚える(PC と切れて案内が消え、つながり直したら数字の画面に戻る)
//
// 版 25(2026-12-04、人の要望・承認。SPEC_次の操作の指示.md): 次の操作の指示を下の知らせの帯に出す
//   - PC は測っている波形から次の操作を決め、ADVICE:<1 行目>|<2 行目> で送る(変わったときと 1 秒ごと。学習モードだけ)
//   - 下の帯は、ふだんは指示(紺の地。1 行目が指示、2 行目が過去の例か読めている値)。PC と切れたとき・返事が無いときは、
//     今までどおりの赤・黄土色の知らせ(つながり直すまで)。「記録しました」・断られた理由などの知らせは今までどおり出し、
//     3 秒たったら指示に戻す(人の写真と指示「指示は常にここ、接続エラーのときは今の状態」)
//   - 切れている間は古い指示を出さない(切れたら指示を消し、つながり直して次の ADVICE: で出す)
//
// PC とのやり取り(LF の行単位。USB-C の内蔵 USB シリアル、または Wi-Fi の TCP。どちらも同じ行):
//   PC → パネル  AS100201_PANEL_PING           → パネルは AS100201_PANEL_READY:27 を返す(この道が今の道になる)
//   パネル → PC  DIAG_FRAME:<連番>:<millis>     250ms ごと(PC はこれが 1 秒止まると操作を受け付けない)
//   パネル → PC  DIAG_BOOT:1                    起動通知(USB)
//   パネル → PC  BATT:<残量%>:<電圧mV>:<充電中 0/1>  30 秒ごと(電池が無いときは残量 -1)
//   パネル → PC  PHASE:PC1|PC2|PC3|CR1|CR2|CR3 / VALVE / REMEASURE / STOP(版 6。位相3 は版 8。返事 ACK は表示しない)
//   パネル → PC  FOCUS:SERIAL                   番号の案内を出している間に触れた(2026-12-04。版 27 からは送らない)
//   パネル → PC  SERIAL:<数字> / SERIAL:<数字>:CONTINUE  数字の画面の「決定」・確かめの画面の「はい、続きにする」(版 27)
//   PC → パネル  SERIALASK:<番号>:<文>          前に記録がある番号。続きにするかを確かめる(版 27。ACK / NAK の代わりの返事)
//   パネル → PC  PAUSE(版 18。上の帯の一時停止。PC は測っていれば止めて保存し、指令信号も止める。台帳にほかの行は書かない)
//   パネル → PC  ACT:MAG / ACT:DEMAG:FULL / ACT:DEMAG:TAP:START|DONE|FAIL|CANCEL(版 11。FAIL は版 17)/ ACT:NOZZLE:P|R:START|DONE|CHECK|FAIL|CANCEL(CHECK は版 9、FAIL は版 16)/ ACT:SPACER:P|R:UP|DOWN:<入れた厚さ>:<外した厚さ>:<入れた差>:<外した差>(版 22。版 20・21 は外した差なし、版 15〜19 は差なし)/ DONE / UNDO
//               操作の行には、後ろに :MOVED(測定中に動かした)が付くことがある(版 5。戻る CANCEL には付かない)
//   パネル → PC  HOME / SELECT / NOZZLE:P / NOZZLE:R / DEMAG:TAP   画面の位置(1 画面目 / 操作を選んでいる途中 / ノズルの画面 /
//               ちょんちょんの画面(版 11)。返事なし)
//   PC → パネル  ACK:<受け取った行> / NAK:<理由>(理由は日本語 UTF-8)
//   PC → パネル  LAST:M:<説明> / LAST:O:<説明> / LAST:  直前の記録(測定 / 操作 / 取り消せるものなし。版 5)。
//               記録が変わったときと、画面の位置を受けるたび(1 秒ごと)に届く
//               LAST:X:<理由> は取消そのものを受け付けない(シリアル番号が入っていない。2026-11-27 に足した)。
//               取消を押しても確認を開かず、NAK と同じく理由を出す。番号が無いときは「バルブを動かす」も NAK で断られ、1 画面目に戻る
//   PC → パネル  STATE:<L|N>:<測っている位相 PC1 など、止まっていれば ->:<処理中 0|1>:<電流 6 つ 例 255U / -238D>
//               (版 6 から。電流は mA の 10 倍と向き U 上り / D 下り。版 6 は位相°だった。版 8 で PC1・2・3、CR1・2・3 の 6 つ)
//   PC → パネル  GOTO:NOZZLE:P|R / GOTO:DEMAG:TAP(「合わせた」を取り消したとき、ノズル・ちょんちょんの画面へ戻す。後者は版 11)/ MSG:<E|W|I>:<文>(後から分かった知らせ)
//   PC → パネル  NOZZLECHECK:<0|1>:<0|1>  今の番号のノズル P 側・R 側を確かめたか(版 10)。LAST: と同じ時に届く(1 秒ごと)
//   PC → パネル  MAXFLOWCHECK:<0|1>  最大流量の確認が済んだか(版 14)。NOZZLECHECK: と同じ時に届く
//   PC → パネル  MAXFLOWLIVE:<PC>;<CR>  ②で今の測定の間に読んだ最大流量(版 21)。項目は「-」(まだ)か <H|M|L|N>|<短い文>。
//               読めたときと、NOZZLECHECK: と同じ時に届く
//   PC → パネル  REWORK:<0|1>  手順外の手直しの途中か(版 19)。NOZZLECHECK: と同じ時に届く
//   パネル → PC  ACT:REWORK:START|DONE(版 19。手順外の手直しを始める・終えた)
//   パネル → PC  ACT:WAVEBAD:<PC|CR|BOTH>:<FLOW|RISE|BOTH>(版 26。判定の結果の画面の「波形がおかしい」。PC は波形異常の行と手直しの始めを書く)
//   PC → パネル  JUDGEOK:<0|1>:<そろっていない項目の文>  完了の前の判定が合格か(版 23)。NOZZLECHECK: と同じ時と、判定のあとに届く
//   パネル → PC  DONE:FORCE(版 23。判定が合格になっていないまま完了する)
//   パネル → PC  REMEASURE:OPS(版 24。再調整の画面の「測り直す」。PC は止める前の位相で測り始める)
//   PC → パネル  JUDGE:<…>(版 13)/ MAXFLOW:<…>(版 14)  判定・最大流量の確認の結果
//   パネル → PC  JUDGE(版 13)/ ACT:MAXFLOW:DONE(版 14)
//   PC → パネル  ADVICE:<1 行目>|<2 行目>  次の操作の指示(版 25)。変わったときと、NOZZLECHECK: と同じ時に届く。空なら指示なし
//   Arduino 向けの AS100201_PING や知らない行は無視する。
//
// Arduino IDE の設定(ツール メニュー):
//   ボード: M5Tab5(esp32 by Espressif Systems 3.3 系)
//   USB Mode: Hardware CDC and JTAG
//   USB CDC On Boot: Enabled          ← これが無いと USB-C から PC に行が届かない
//   ライブラリ: M5Unified / M5GFX(0.3.0 で確認)
//   書き込めないときは、リセットボタンを 2 秒ほど長押しして緑の LED が速く点滅する状態(書き込み待ち)にしてから書き込む。

#include <M5Unified.h>
#include <WiFi.h>
#include <lwip/sockets.h>

// ---- 取り決め ----------------------------------------------------------
static const char* const HELLO_REQUEST = "AS100201_PANEL_PING";
static const char* const HELLO_REPLY = "AS100201_PANEL_READY:27";  // 版 27。PC 側 As100201PanelProtocol.PanelVersion と揃える
static const char* const MOVED_SUFFIX = ":MOVED";                   // 測定中に動かした印(版 5)

// スペーサーの箱の表示(厚さ mm)。2026-11-13 に箱の写真 3 枚から読み取った(手書きの札は読み違いがありうる。実物で確かめる)。
// 箱が増えたら、ここと PC 側 As100201SpacerCatalog(開発用の代わりのパネルの選択肢)の両方を直す。
// 0.2・0.3 台 / 0.4 台 / 0.5 台以上 の 3 つのタブに分けて出す(1 タブ 5 列。20 個までなら 4 段に収まる)。
static const char* const SPACER_THICKNESSES[] = {
  "0.271", "0.298", "0.300", "0.310", "0.320", "0.325", "0.330", "0.340", "0.348", "0.350",
  "0.358", "0.360", "0.363", "0.370", "0.375", "0.380", "0.390", "0.394", "0.398",
  "0.400", "0.410", "0.416", "0.420", "0.425", "0.427", "0.430", "0.440", "0.450", "0.458",
  "0.460", "0.465", "0.470", "0.480", "0.483", "0.485", "0.490",
  "0.500", "0.510", "0.520", "0.530", "0.540", "0.542", "0.550", "0.560", "0.568", "0.570",
  "0.580", "0.590", "0.593",
};
const int SPACER_COUNT = sizeof(SPACER_THICKNESSES) / sizeof(SPACER_THICKNESSES[0]);
static const char* const SPACER_TAB_LABELS[] = {"0.2・0.3 台", "0.4 台", "0.5 台〜"};
const int SPACER_TABS = 3;
// 2026-11-19 に 7 列を Tab5 で試したら数字が窮屈で読みにくかった(人)。5 列に戻し、厚さのページの題名をなくして
// 空いた高さでボタンを高くした(人の決定)。
const int SPACER_COLUMNS = 5;
// 版 15: 厚さのページのタブの段の左の端に出す札(「外した」「入れた」)の幅。
const int SPACER_PICK_LABEL_W = 130;
// 2026-12-02(人の指摘「外す・入れるの文字が小さく、今外したスペーサーを選ぶと気づきにくい」): 右の列の上に、
// どちらのページかの大きな案内(drawSpacerPickGuide)を出す高さ。「戻る」はその下に縮める。
const int SPACER_GUIDE_H = 380;

// 版 15(2026-12-01、人の決定): 表示との差(μm)のページはやめた(ミクロン単位の差は簡易に測れない)。
// 代わりに、外した厚さを同じ並びのページで選ぶ。
// 版 20(2026-12-03、人の決定「簡易的に測ることにした」): 表示との差のページを、入れた厚さのあとに戻した。
// 表示との差(μm)の選択肢。だいたい ±3μm 違うとのこと(人の話)。広げるときはここだけ直す(PC は ±50 まで受け付ける)。
static const char* const SPACER_DIFFS[] = {"-3", "-2", "-1", "0", "+1", "+2", "+3"};
const int SPACER_DIFF_COUNT = sizeof(SPACER_DIFFS) / sizeof(SPACER_DIFFS[0]);

// Wi-Fi(Tab5 が親機)。名前とパスワードはここにだけ書く(2026-11-13、AI の仮決め)。変えたら書き込み直し、
// PC の子機の Wi-Fi の登録もし直す。IP とポートは PC 側 As100201PanelNetworkSettings と揃える。
static const char* const WIFI_SSID = "AS100201_PANEL";
static const char* const WIFI_PASSWORD = "as100201-panel";   // 8 文字以上
const IPAddress PANEL_IP(192, 168, 4, 1);                    // 社内 LAN と同じ範囲なら PC 側と両方を変える
const uint16_t PANEL_PORT = 50201;

// PC の子機がいきなり抜けたときに気づくための TCP keepalive(2026-11-19、AI の仮決め)。PC は定期応答(250ms ごと)に
// TCP の受け取り(ACK)を返すので、ふだんは何かが届き続ける。最後に届いてから IDLE 秒で問い合わせを始め、
// INTERVAL 秒おきに COUNT 回答えがなければ閉じる(合わせて約 6 秒)。数秒の電波の途切れでは切らない。
const int WIFI_KEEPALIVE_IDLE_S = 3;
const int WIFI_KEEPALIVE_INTERVAL_S = 1;
const int WIFI_KEEPALIVE_COUNT = 3;

// 無線用チップ ESP32-C6 の電源(WLAN_PWR_EN)。I/O 拡張チップ 2 個目(PI4IOE5V6408、I2C 0x44 = M5Unified の
// getIOExpander(1))の P0 で、High で電源が入る(M5GFX の Tab5 の電源投入手順で 0x44 の出力を 0x89 にしている)。
// 本体だけが再起動しても M5GFX は P0 を High のまま書くので、C6 は止まらない。そのため起動時に自分で切って入れ直す。
const uint8_t WIFI_CHIP_POWER_EXPANDER = 1;
const uint8_t WIFI_CHIP_POWER_PIN = 0;
const unsigned long WIFI_CHIP_OFF_MS = 300;        // 切っておく時間(AI の仮決め)
const unsigned long WIFI_CHIP_BOOT_MS = 500;       // 入れてから Wi-Fi を始めるまで(この後の Wi-Fi の準備でも C6 の起動を待つ)

const unsigned long BATTERY_INTERVAL_MS = 30000;   // 電池残量を読んで送る間隔
const int LOW_BATTERY_LEVEL = 20;                  // これ以下で画面の残量を警告の色にする(PC のログと同じ値)
const int BATTERY_MIN_PRESENT_MV = 4000;           // これ未満の電圧は電池なし(PC の As100201PanelBattery.MinPresentMillivolts と揃える)
const int BATTERY_MIN_PLAUSIBLE_MV = 6000;         // 4000 以上でこれ未満は 2 セルではありえないので読み違いとして捨てる(版 7)
const unsigned long DIM_AFTER_MS = 60000;          // 触らなければ画面を暗くするまで(AI の仮決め。実物で決める)
// ボタンを確定したあと、次のタッチを受け付けない時間(2026-12-02、人の指摘: 指が短い間に 2 回触れて、
// 次の画面の同じ位置のボタンまで押してしまう。スイッチのチャタリングではない)。値は AI の仮決め。実物で決める。
const unsigned long TOUCH_GUARD_MS = 400;
// 版 27: 数字の画面で打てる桁(PC は 6 桁以上を打ち間違いとして断る)。
const int SERIAL_MAX_DIGITS = 5;
const uint8_t DIM_BRIGHTNESS = 24;                 // 暗いときの明るさ(0〜255。状態は読める程度。実物で決める)
const unsigned long FRAME_INTERVAL_MS = 250;
const unsigned long REPLY_TIMEOUT_MS = 2000;   // 送ってから ACK / NAK が来ないと「返事なし」を出す
// USB の「つながっていない」がこの時間続いたときだけ「PC と切れました」にする。
// ESP32 の内蔵 USB シリアルの接続判定((bool)Serial)は、正常な接続でも一瞬 false になることがある
// (esp32 3.3.12 の HWCDC.cpp の注記)。1 回の false で切れたとすると、通信が続いているのに表示だけ切れる。
const unsigned long DISCONNECT_CONFIRM_MS = 1500;

// 横置きの向き。上下が逆に見えたら true にして書き込み直す。
const bool FLIP_LANDSCAPE = false;

// ---- 色 ----------------------------------------------------------------
uint16_t C_BG, C_HEADER, C_TEXT, C_SUBTEXT, C_OP, C_DONE, C_UNDO, C_BACK, C_SELECTED, C_UNSELECTED,
    C_DISABLED, C_DISABLED_TEXT, C_PRESSED, C_YES, C_MSG_INFO, C_MSG_OK, C_MSG_WARN, C_MSG_ERROR, C_MSG_WARN_TEXT,
    C_PC, C_CR, C_VALVE, C_PICK_OUT, C_REWORK, C_ADVICE, C_ADVICE_TEXT;

// ---- 画面とボタン -------------------------------------------------------
// 版 6: OPS(操作の画面)を足し、NOZZLE はノズルの立ち上がりを合わせる画面にした。
// 版 11: TAP(ちょんちょんで合わせる画面。ノズルの画面と同じく測定できる)を足した。
// 版 13: RESULT(判定の結果の画面)を足した。
// 版 14: FLOW_RESULT(最大流量の確認の結果の画面)を足した。②そのものは HOME の代わりに出す(maxFlowGateShown)。
// 版 15: SPACER_DIFF(表示との差)をなくした。SPACER_PICK は外した厚さ・入れた厚さの 2 ページに使う(spacerPickRemoved)。
// 版 20: SPACER_DIFF(入れた厚さの表示との差)を戻した。入れた厚さのページのあとに出す。
// 2026-12-03: SPACER_WARN(向きと厚さが合わないときの警告。入れた厚さのページと差のページの間に出す)を足した。
// 版 23: DONE_CONFIRM(判定が合格になっていないときの完了の確認)を足した。
// 版 26: WAVE_BAD(判定の結果の画面の「波形がおかしい」から。側と使えない値を選ぶ)を足した。
// 2026-12-04: SKIP_CONFIRM(①②の画面の「③」の枠から。①②を飛ばすかの確かめ)を足した。
enum Screen : uint8_t { HOME, OPS, DEMAG, NOZZLE, TAP, SPACER, SPACER_PICK, SPACER_DIFF, SPACER_WARN, UNDO_CONFIRM, RESULT, FLOW_RESULT, DONE_CONFIRM, WAVE_BAD, SKIP_CONFIRM };

enum ButtonId : uint8_t {
  B_NONE, B_MAG, B_DEMAG, B_NOZ_P, B_NOZ_R, B_SPC_P, B_SPC_R, B_DONE, B_UNDO,
  B_BACK, B_FULL, B_TAP, B_UP, B_DOWN, B_YES, B_NO,
  B_TAB, B_THICK, B_DIFF, B_NOT_MEASURED, B_MOVED,
  B_PHASE, B_VALVE, B_STOP, B_ALIGNED, B_REMEASURE, B_CHECKED, B_FAILED, B_TAP_DONE, B_TAP_FAILED, B_DC,
  B_JUDGE, B_CLOSE, B_FLOW_DONE, B_PAUSE, B_REWORK_START, B_REWORK_DONE,
  B_SPC_FLIP, B_SPC_REPICK_REMOVED, B_SPC_REPICK_INSERTED,  // 向きと厚さが合わないときの警告の画面(2026-12-03)
  B_FORCE_DONE,  // 完了の確認の画面の「それでも完了する」(版 23)
  B_TO_FLOW,     // ①の画面の「最大流量の確認へ進む」(2026-12-03)
  B_WAVE_BAD, B_WAVE_SIDE, B_WAVE_VALUE,  // 版 26: 判定の結果の画面の「波形がおかしい」・側(PC / CR / 両方)・使えない値
  B_SKIP_GATES, B_SKIP_YES,  // 2026-12-04: ①②の画面の右上の「③」の枠・確かめの画面の「はい、③へ進む」
  // 版 27: 数字の画面の数字(value 0〜9)・消す・全部消す・決定と、確かめの画面の「はい、続きにする」「いいえ、入れ直す」
  B_KEY_DIGIT, B_KEY_DEL, B_KEY_CLEAR, B_SERIAL_DECIDE, B_SERIAL_YES, B_SERIAL_NO
};

// 版 27: シリアル番号が入っていない間(serialMissingShown)の画面。案内 → 数字の画面 → (前に記録があれば)確かめの画面。
// screen は HOME のまま(PC には HOME を送る。PC は 1 画面目でないと番号を決めない)。
enum SerialEntry : uint8_t { SE_GUIDE, SE_KEYPAD, SE_ASK };
SerialEntry serialEntry = SE_GUIDE;
String serialDigits;     // 打った数字(番号が入るまで覚える)
String serialAskNumber;  // PC が SERIALASK: で知らせた番号(例 SN163)と今までの記録の文
String serialAskText;

// 発振器のボタン(版 6)。PHASE:<名前> で送る。位相の値は PC が STATE: で知らせる(PC の画面の位相の欄)。
// 版 8: 位相3 を足した。前の 3 つが PC、後の 3 つが CR(PHASE_PER_SIDE)。
static const char* const PHASE_CODES[] = {"PC1", "PC2", "PC3", "CR1", "CR2", "CR3"};
const int PHASE_COUNT = 6;
const int PHASE_PER_SIDE = 3;

struct Button {
  int16_t x, y, w, h;
  ButtonId id;
  const char* label;   // 2 行にするときは '\n' で区切る
  uint16_t color;
  bool selected;       // 選択中の表示(タブ・前回の厚さ)
  int8_t value;        // タブ・厚さ・差の番号(それ以外は -1)
};

const int MAX_BUTTONS = 32;
Button buttons[MAX_BUTTONS];
int buttonCount = 0;

Screen screen = HOME;
char side = 'P';         // ノズル・スペーサーの P / R
bool spacerUp = true;    // スペーサーの向き(上げる / 下げる)
int spacerTab = 1;       // 厚さのページで開いているタブ(初めは 0.4 台)
int spacerIndex = -1;    // 選んだ(入れた)厚さ(SPACER_THICKNESSES の番号。まだなら -1)
// 版 15: 厚さのページが「外した厚さ」(true)か「入れた厚さ」(false)か。外した厚さの番号(まだなら -1)。
bool spacerPickRemoved = true;
int removedIndex = -1;
// 版 22: 差のページが外す厚さの差(true)か入れる厚さの差(false)か。選んだ外す差(SPACER_DIFFS の番号。測っていないは
// SPACER_DIFF_NA、まだなら -1)。
bool spacerDiffRemoved = false;
const int SPACER_DIFF_NA = 100;
int removedDiffIndex = -1;
// 関数(spacerTabOf など)は Path の宣言より後に書く。Arduino が最初の関数の前に関数の宣言を自動で入れるため、
// ここより前に関数があると、Path を使う関数の宣言が Path より前に入ってコンパイルできない。

// ---- 状態 ---------------------------------------------------------------
// PC への道。PC の確認(PING)が最後に届いた道が「今の道」(なければ PATH_NONE)。
enum Path : uint8_t { PATH_NONE, PATH_USB, PATH_WIFI };
Path currentPath = PATH_NONE;

bool usbConnected = false;    // PC が USB シリアルを開いている(一瞬の揺れは無視した値)
unsigned long lastUsbSeenAt = 0;  // 最後に USB がつながっていると見えた時刻(受信があったときも含む)
bool lostShown = false;       // 「PC と切れました」を出したあと、まだつながり直していない

bool wifiStarted = false;     // Wi-Fi の親機を始められた
// Wi-Fi の切り分け用(2026-11-17)。USB の確認に答えたあとに DIAG_WIFI: で PC へ送る(PC はログに残すだけ)。
bool wifiPowerOffOk = false, wifiPowerOnOk = false, wifiPowerReadback = false;
unsigned long wifiStartMs = 0;
WiFiServer server(PANEL_PORT);
WiFiClient wifiClient;        // PC からの TCP 接続(1 本だけ。新しい接続が来たら古い方を閉じる)
// 子機が親機から離れた知らせ(Wi-Fi のイベント。別のタスクで呼ばれるので、印だけ付けて loop で見る)。
volatile bool stationLeft = false;

int batteryLevel = -1;        // 残量 %(電池なしは -1)
int batteryMillivolts = 0;
bool batteryCharging = false;
unsigned long lastBatteryAt = 0;

uint8_t normalBrightness = 160;
bool dimmed = false;
unsigned long lastTouchAt = 0;

String pendingLine;           // 送って返事を待っている行(空なら待っていない)
unsigned long pendingAt = 0;
int pressedIndex = -1;          // 押している最中のボタン(buttons の添字。なければ -1)
unsigned long lastActivateAt = 0;   // 最後にボタンを確定した時刻(TOUCH_GUARD_MS の間は次のタッチを受け付けない)
bool activatedOnce = false;         // 起動してから 1 回でも確定した(起動直後に受け付けない時間を作らないため)
// 版 5: 「測定中に動かした」の印(次に確定する操作 1 件に付く)。
bool movedMark = false;
// 版 5: PC から届いた直前の記録(取消の対象)。kind は 'M'(測定)/ 'O'(操作)/ 0(取り消せるものなし)。
// 取消の確認を開いたら known を外し、PC から新しい知らせが届くまで「はい」を押せなくする(古い対象を出さないため)。
bool lastRecordKnown = false;
char lastRecordKind = 0;
String lastRecordText;

// 版 6: PC が STATE: で知らせる今の状態。届くまでは学習モード・止まっている・電流は初期値(PC の位相の初期値 0° / 75° / 140° / 250° の値)。
char panelMode = 'L';          // 'L' 学習モード / 'N' 通常モード
int measuringPhase = -1;       // 測っている位相のボタン(PHASE_CODES の番号。止まっていれば -1)
// 版 12: 測っている DC のボタン(0 = DC+5V、1 = DC-5V、測っていなければ -1)。PC が STATE: で DCP / DCN を送る。
int measuringDc = -1;
static const char* const DC_CODES[] = {"DCP", "DCN"};
static const char* const DC_LABELS[] = {"DC+5V\n+30mA固定", "DC-5V\n-30mA固定"};
bool pcMeasuring = false;      // 測っている(位相を出し直さずに始めたとき PC は M を送る。版 7)
bool pcBusy = false;           // PC の処理中(PC / CR で区切って測り直すなど)。この間はボタンを押せない
// 版 7: 位相の点の電流(mA の 10 倍、符号付き)と、そこから上るか(PC が換算して送る)。
int phaseTenthsMilliamps[PHASE_COUNT] = {0, 255, 31, 136, -238, -31};
bool phaseRising[PHASE_COUNT] = {true, true, false, false, false, false};
char phaseLabels[PHASE_COUNT][24];   // ボタンの名前(例 "PC\n+25.5mA↑")
// 版 10: 今の番号のノズル P 側・R 側を確かめたか(PC が NOZZLECHECK: で知らせる。届くまでは確かめていない)。
bool nozzleCheckedP = false, nozzleCheckedR = false;
// 版 13: PC から届いた判定の結果。0 PC 立ち上がり・1 PC 定格・2 CR 立ち上がり・3 CR 定格。印は 'O' / 'X' / 'N'。
char judgeMarks[4] = {'N', 'N', 'N', 'N'};
String judgeTexts[4];
String judgeRanges[2];
// 版 14: 今の番号の最大流量の確認(②)が済んだか(PC が MAXFLOWCHECK: で知らせる。届くまでは済んでいない)。
bool maxFlowChecked = false;
// 2026-12-03(人の要望): ①が両方済んだあと、「最大流量の確認へ進む」を押したか。押すまでは①の画面のまま(位置再確認を選べる)。
// PC には知らせない(パネルだけが覚える)。①が最初からになったとき(NOZZLECHECK で済んでいないに戻ったとき)に下ろす。
bool flowGateChosen = false;
// 2026-12-04(人の要望と選択): ①②の画面の右上の「③」の枠から、①②を飛ばして 1 画面目へ進んだか。PC には知らせない
// (パネルだけが覚える。台帳にも残さない)。次の操作の記録・手直しを終えた・①が最初からになった・番号が無くなった・
// 番号を入れ直したときに下ろす(clearGatesSkipped)。
bool gatesSkipped = false;
// 最後に取消(UNDO)か合わせ始めの取消(ノズル・ちょんちょんの「戻る」の :CANCEL)を送った時刻。PC はどちらでも取り消せる
// 記録を空にする(LAST:)。LAST: が空になったのがこれらのせいか、番号を入れ直したせいかを見分ける(2026-12-04)。
unsigned long undoSentAt = 0;
bool undoSentOnce = false;
const unsigned long UNDO_LAST_WINDOW_MS = 5000;
// 版 19: 今の番号が手順外の手直しの途中か(PC が REWORK: で知らせる。届くまでは手直し中でない)。
bool reworking = false;
// 版 26: 「波形がおかしい」の選ぶ画面で選んだ側(-1 まだ・0 PC・1 CR・2 両方)。選ぶ画面を開くたびに -1 に戻す。
int waveSide = -1;
static const char* const WAVE_SIDE_CODES[] = {"PC", "CR", "BOTH"};
static const char* const WAVE_SIDE_LABELS[] = {"PC", "CR", "両方"};
static const char* const WAVE_VALUE_CODES[] = {"FLOW", "RISE", "BOTH"};
static const char* const WAVE_VALUE_LABELS[] = {"最大流量が\n使えない", "立ち上がりが\n使えない", "どちらも\n使えない"};
// 版 23: 完了の前の判定が合格か(PC が JUDGEOK: で知らせる。届くまでは合格でない)と、そろっていない項目の文(「、」区切り)。
bool judgeOk = false;
String judgeMissing;
// 版 14: PC から届いた最大流量の確認の結果。0 PC・1 CR。印は 'H' 高い / 'M' 合う / 'L' 低い / 'N' 読めなかった。
char flowLevels[2] = {'N', 'N'};
String flowTexts[2];
String flowRange;
// 版 21: ②で今の測定の間に PC が読んだ最大流量(MAXFLOWLIVE:)。0 PC・1 CR。印は '-' まだ / 'H' 'M' 'L'(済み)/ 'N' 読めなかった。
char flowLiveLevels[2] = {'-', '-'};
String flowLiveTexts[2];
char flowLiveLabels[2][96];   // 済みのボタンの名前(例 "PC 済み・合う\n3.68 L/min")
// ②のボタン(版 21): PC の位相2 と CR の位相2(PHASE_CODES の番号)。
const int FLOW_PHASES[2] = {1, 4};

enum MessageKind : uint8_t { MSG_INFO, MSG_OK, MSG_WARN, MSG_ERROR };
MessageKind messageKind = MSG_INFO;
String messageTitle = "起動しました";
String messageDetail = "PC のアプリで「学習モード」を選ぶと、つながります";
// 版 25: 知らせを出した時刻と、つながり直すまで残す知らせ(切れた・返事が無い)か。残さない知らせは ADVICE_AFTER_MS で指示に戻す。
unsigned long messageAt = 0;
bool messageSticky = false;
// 版 25: PC から届いた次の操作の指示(ADVICE:)。空なら指示なし(今までどおり知らせだけ)。
String adviceTitle;
String adviceDetail;
const unsigned long ADVICE_AFTER_MS = 3000;
bool messageExpiredDrawn = false;   // 3 秒たって指示に戻す描き直しを済ませたか

bool dirty = true;
unsigned long frameSequence = 0;
unsigned long lastFrameAt = 0;
String reportedScreen;               // PC に最後に送れた画面の位置(HOME / SELECT / NOZZLE:P / NOZZLE:R。空ならまだ・送り直す)
unsigned long lastSelectionAt = 0;
const unsigned long SELECTION_RESEND_MS = 1000;   // 変わらなくても送り直す間隔(PC が取りこぼしても 1 秒で揃う)

// 道ごとの受信途中の行。
struct LineReader {
  char line[768];   // 版 13: 判定の結果(JUDGE:)は日本語で 300 バイトを超えるので広げた(前は 256)
  size_t length = 0;
  bool overflow = false;
};
LineReader usbReader, wifiReader;

// 厚さのタブ(0=0.2・0.3 台、1=0.4 台、2=0.5 台以上)。
int spacerTabOf(int index) {
  char c = SPACER_THICKNESSES[index][2];   // "0.450" の小数 1 桁目
  return c <= '3' ? 0 : c == '4' ? 1 : 2;
}

// ---- 文言 ---------------------------------------------------------------
// PC の台帳・ログと同じ言葉で、送った行を人に見せる名前にする。
String describe(const String& line) {
  // 版 5: 後ろの :MOVED は印。外した残りを名前にして、印を書き足す。
  if (line.startsWith("ACT:") && line.endsWith(MOVED_SUFFIX))
    return describe(line.substring(0, line.length() - strlen(MOVED_SUFFIX))) + "・測定中に動かした";
  if (line == "DONE") return "完了";
  if (line == "DONE:FORCE") return "完了（判定が未合格のまま）";   // 版 23
  if (line == "UNDO") return "取消";
  if (line == "ACT:MAG") return "着磁";
  if (line == "ACT:DEMAG:FULL") return "減磁（しっかり）";
  if (line == "ACT:DEMAG:TAP") return "減磁（ちょんちょん）";
  // 版 11: ちょんちょんの合わせ始め・合わせた・戻る。
  if (line == "ACT:DEMAG:TAP:START") return "減磁（ちょんちょん・合わせ始め）";
  if (line == "ACT:DEMAG:TAP:DONE") return "ちょんちょんで合わせた";
  if (line == "ACT:DEMAG:TAP:FAIL") return "減磁（ちょんちょん・合わせられない）";   // 版 17
  if (line == "ACT:DEMAG:TAP:CANCEL") return "減磁（ちょんちょん・戻る）";
  if (line == "VALVE") return "再調整";   // 2026-12-03: 名前だけ「バルブを動かす」から変えた(行は VALVE のまま)
  if (line == "REMEASURE") return "測り直す";
  if (line == "REMEASURE:OPS") return "測り直す（再調整の画面）";   // 版 24
  if (line == "STOP") return "測定停止";
  if (line == "JUDGE") return "判定";   // 版 13
  if (line == "ACT:MAXFLOW:DONE") return "最大流量を確認した";   // 版 14
  if (line == "PAUSE") return "一時停止";   // 版 18
  if (line == "ACT:REWORK:START") return "手順外の手直しを始める";   // 版 19
  if (line == "ACT:REWORK:DONE") return "手順外の手直しを終えた";
  if (line.startsWith("ACT:WAVEBAD:")) return "波形がおかしい（手直しを始める）";   // 版 26
  // 版 27: SERIAL:<数字>[:CONTINUE] → 「シリアル番号 SN 163」(続きなら後ろに「（続き）」)。
  if (line.startsWith("SERIAL:")) {
    String rest = line.substring(7);
    bool cont = rest.endsWith(":CONTINUE");
    if (cont) rest = rest.substring(0, rest.length() - strlen(":CONTINUE"));
    return "シリアル番号 SN " + rest + (cont ? "（続き）" : "");
  }
  // 版 12: DC のボタン。
  if (line == "PHASE:DCP") return "DC+5V";
  if (line == "PHASE:DCN") return "DC-5V";
  if (line.startsWith("PHASE:") && line.length() == 9) {
    // PHASE:PC1 → 「PC 位相1」
    return line.substring(6, 8) + " 位相" + line.charAt(8);
  }
  if (line.startsWith("ACT:NOZZLE:")) {
    // ACT:NOZZLE:<P|R>:<START|DONE|CANCEL>(版 6)
    char s = line.charAt(11);
    if (line.endsWith(":DONE")) return String(s) + " 側の立ち上がりを合わせた";
    if (line.endsWith(":CHECK")) return String("ノズル ") + s + " 側（見ただけ）";
    if (line.endsWith(":FAIL")) return String("ノズル ") + s + " 側（合わせられない）";   // 版 16
    if (line.endsWith(":CANCEL")) return String("ノズル ") + s + " 側（戻る）";
    return String("ノズル ") + s + " 側（合わせ始め）";
  }
  if (line.startsWith("ACT:SPACER:")) {
    // ACT:SPACER:<P|R>:<UP|DOWN>:<入れた厚さ>:<外した厚さ>:<差>(版 20)。PC のログと同じく「0.550→0.540・差+2μm」と出す。
    // (版 15〜19 は差の所を外した厚さとして読まず、「・差0.550μm」のように出ていた)
    // 版 22: 8 つ目に外した差。「0.550→0.540・差+2μm・外した差-1μm」と出す(PC のログと同じ)。後ろの :MOVED は外して読む。
    String body = line.endsWith(MOVED_SUFFIX) ? line.substring(0, line.length() - strlen(MOVED_SUFFIX)) : line;
    char s = body.charAt(11);
    bool up = body.indexOf(":UP:") > 0;
    String f[4];   // 入れた厚さ・外した厚さ・入れた差・外した差
    int start = body.indexOf(':', body.indexOf(':', 11) + 1) + 1;   // 向きの次
    for (int i = 0; i < 4; ++i) {
      int end = body.indexOf(':', start);
      f[i] = end < 0 ? body.substring(start) : body.substring(start, end);
      start = end < 0 ? body.length() : end + 1;
    }
    auto diffText = [](const String& d) { return d == "NA" ? String("差未測定") : String("差") + d + "μm"; };
    return String("スペーサー ") + s + " 側（" + (up ? "上げる" : "下げる") + "・" + f[1] + "→" + f[0] + "・" + diffText(f[2]) +
           "・外した" + diffText(f[3]) + "）";
  }
  return line;
}

void setMessage(MessageKind kind, const String& title, const String& detail) {
  messageKind = kind;
  messageTitle = title;
  messageDetail = detail;
  messageAt = millis();
  messageExpiredDrawn = false;
  messageSticky = false;
  dirty = true;
}

// つながり直す(か次の知らせが来る)まで残す知らせ(版 25。PC と切れた・返事が無い)。指示に戻さない。
void setStickyMessage(MessageKind kind, const String& title, const String& detail) {
  setMessage(kind, title, detail);
  messageSticky = true;
}

// 下の帯に指示を出すか(版 25)。PC とつながっていて指示があり、残す知らせが無く、知らせが無いか出してから 3 秒たったとき。
bool adviceShown() {
  if (currentPath == PATH_NONE || adviceTitle.length() == 0 || messageSticky) return false;
  return messageTitle.length() == 0 || millis() - messageAt >= ADVICE_AFTER_MS;
}

// 断られた理由を下の帯に大きく出す(版 7、2026-11-27 人の指摘。「記録できませんでした：ノズル P 側（合わせ始め）」のように
// 押したボタンを大きく出しても作業者には関係なく、なぜできないか(シリアル番号が入っていない、など)を伝えたい)。
// 理由に「（…）」があれば、前を題名、括弧の中を下の行(どうすればよいか)に出す。押したボタンの名前は出さない。
// NAK と、取消を押したときの LAST:X:(番号が入っていない)で同じ出し方にする。
void showRefusal(String reason, const char* fallback) {
  String detail = "";
  int open = reason.indexOf("（");
  if (open > 0) {
    int close = reason.lastIndexOf("）");
    detail = close > open ? reason.substring(open + strlen("（"), close) : reason.substring(open + strlen("（"));
    reason = reason.substring(0, open);
  }
  if (reason.endsWith("。")) reason = reason.substring(0, reason.length() - strlen("。"));
  if (reason.length() == 0) reason = fallback;
  setMessage(MSG_ERROR, reason, detail);
}

const char* pathName(Path path) {
  return path == PATH_USB ? "USB" : path == PATH_WIFI ? "Wi-Fi" : "なし";
}

bool wifiClientAlive() {
  return wifiClient && wifiClient.connected();
}

// その道が今もつながっているか(USB は揺れを除いた値、Wi-Fi は TCP の接続)。
bool pathAlive(Path path) {
  return path == PATH_USB ? usbConnected : path == PATH_WIFI ? wifiClientAlive() : false;
}

// ---- 送信 ---------------------------------------------------------------
// USB: PC がポートを開いていないときに書き込みで止まらないよう、送れる分が空いているときだけ送る。
// (bool)Serial は見ない(一瞬 false になるため)。つながっていない間に書いた分は ESP32 の送信バッファに
// 残り、あふれたら古い方から捨てられる(HWCDC の動き)。操作の行を送ってよいかは sendCommand が決める。
bool writeUsb(const char* line) {
  size_t length = strlen(line) + 2;
  if (Serial.availableForWrite() < (int)length) return false;
  Serial.print(line);
  Serial.print("\r\n");
  return true;
}

void dropWifiClient() {
  if (wifiClient) wifiClient.stop();
  wifiReader.length = 0;
  wifiReader.overflow = false;
}

// Wi-Fi: 画面を止めないよう、待たずに送る(WiFiClient::write は相手が受け取らないと最大 10 秒ほど待つため使わない)。
// 送り切れなかったら行が途中で切れるので、接続ごと閉じる(PC は定期応答が止まったことで気づき、つなぎ直す)。
bool writeWifi(const char* line) {
  if (!wifiClientAlive()) return false;
  char buffer[300];
  int length = snprintf(buffer, sizeof(buffer), "%s\r\n", line);
  if (length <= 0 || length >= (int)sizeof(buffer)) return false;
  int sent = ::send(wifiClient.fd(), buffer, length, MSG_DONTWAIT);
  if (sent == length) return true;
  dropWifiClient();
  return false;
}

bool writeLine(Path path, const char* line) {
  if (path == PATH_USB) return writeUsb(line);
  if (path == PATH_WIFI) return writeWifi(line);
  return false;
}

// 返事(ACK)を下の帯に出さない行(版 6)。測っている位相は枠で分かり、画面も移るので、知らせは要らない。
bool quietReply(const String& line) {
  return line.startsWith("PHASE:") || line == "VALVE" || line == "REMEASURE" || line == "REMEASURE:OPS" || line == "STOP";
}

// 行を送って返事を待つ。next: 送ったあとに出す画面。送れなければ画面は変えずに知らせる。
void sendCommand(const String& line, Screen next) {
  pressedIndex = -1;
  if (currentPath == PATH_NONE || !pathAlive(currentPath) || !writeLine(currentPath, line.c_str())) {
    setMessage(MSG_ERROR, "送れませんでした：" + describe(line),
               "USB ケーブル・PC の Wi-Fi・PC のアプリを確かめて、押し直してください");
    return;
  }
  screen = next;
  pendingLine = line;
  pendingAt = millis();
  if (line.startsWith("ACT:")) movedMark = false;   // 印は送れた操作 1 件で使い切る(版 5)
  // 2026-12-04: 取消・合わせ始めの取消のあとに LAST: が空になっても、①②を飛ばした印を下ろさない(番号の入れ直しと見分ける)。
  if (line == "UNDO" || line.endsWith(":CANCEL")) {
    undoSentAt = pendingAt;
    undoSentOnce = true;
  }
  if (quietReply(line)) setMessage(MSG_INFO, "", "");
  else setMessage(MSG_INFO, "送りました：" + describe(line), "PC の返事を待っています…");
}

// 操作の行を送る。「測定中に動かした」の印が入っていれば、後ろに :MOVED を付ける(版 5)。
void sendOperation(const String& line, Screen next) {
  sendCommand(movedMark ? line + MOVED_SUFFIX : line, next);
}

// 今の画面の位置を PC に知らせる行(版 4・6)。
const char* screenLine() {
  // 版 13: 結果の画面は 1 画面目の上に出すだけ。版 14: 最大流量の確認の結果の画面も(②は 1 画面目の代わり)。
  // 版 26: 波形がおかしいの選ぶ画面も、結果の画面の続きなので HOME。
  // 2026-12-04: ①②を飛ばすかの確かめの画面も、①②(HOME)の上に出すだけなので HOME。
  if (screen == HOME || screen == RESULT || screen == FLOW_RESULT || screen == WAVE_BAD || screen == SKIP_CONFIRM) return "HOME";
  if (screen == NOZZLE) return side == 'P' ? "NOZZLE:P" : "NOZZLE:R";
  if (screen == TAP) return "DEMAG:TAP";   // 版 11
  return "SELECT";
}

// 画面の位置を PC に知らせる(版 4・6)。操作を選んでいる途中なら SELECT、1 画面目なら HOME、ノズルの画面なら NOZZLE:P / NOZZLE:R。
// 変わったときと、1 秒ごとに送る。PC は SELECT の間、測定を始めない。送れなければ次の周回でまた送る。
void reportSelection(unsigned long now) {
  if (currentPath == PATH_NONE || !pathAlive(currentPath)) return;
  String line = screenLine();
  if (line == reportedScreen && now - lastSelectionAt < SELECTION_RESEND_MS) return;
  if (!writeLine(currentPath, line.c_str())) return;
  reportedScreen = line;
  lastSelectionAt = now;
}

// 発振器のボタンの名前を電流から作る(版 7。例 "PC\n+25.5mA↑"。0 には符号を付けない)。
void updatePhaseLabels() {
  for (int i = 0; i < PHASE_COUNT; ++i) {
    int tenths = phaseTenthsMilliamps[i];
    int size = abs(tenths);
    const char* sign = tenths > 0 ? "+" : tenths < 0 ? "-" : "";
    snprintf(phaseLabels[i], sizeof(phaseLabels[i]), "%.2s\n%s%d.%dmA%s", PHASE_CODES[i], sign, size / 10, size % 10,
             phaseRising[i] ? "↑" : "↓");
  }
}

// STATE: の電流の 1 つ(版 7。例 255U / -238D / 0U)を読む。形が違えば false。
bool parsePhaseCurrent(const String& text, int& tenths, bool& rising) {
  int n = text.length();
  if (n < 2) return false;
  char direction = text[n - 1];
  if (direction != 'U' && direction != 'D') return false;
  String number = text.substring(0, n - 1);
  for (int i = 0; i < (int)number.length(); ++i)
    if (!isDigit(number[i]) && !(i == 0 && number[i] == '-')) return false;
  if (number.length() == 0 || number == "-") return false;
  tenths = number.toInt();
  rising = direction == 'U';
  return true;
}

// PC の今の状態(版 6。版 7 で位相の所が電流になった)。STATE:<L|N>:<PC1 など / ->:<0|1>:<電流 6 つ(版 8)>。形が違えば何もしない。
void handleState(const String& line) {
  String rest = line.substring(6);
  const int PARTS = 3 + PHASE_COUNT;
  String parts[PARTS];
  int count = 0;
  while (count < PARTS) {
    int colon = rest.indexOf(':');
    if (colon < 0) { parts[count++] = rest; break; }
    parts[count++] = rest.substring(0, colon);
    rest = rest.substring(colon + 1);
  }
  if (count != PARTS || parts[0].length() != 1 || (parts[0][0] != 'L' && parts[0][0] != 'N')) return;
  int measuring = -1;
  for (int i = 0; i < PHASE_COUNT; ++i) if (parts[1] == PHASE_CODES[i]) measuring = i;
  int measuringDcNow = parts[1] == DC_CODES[0] ? 0 : parts[1] == DC_CODES[1] ? 1 : -1;   // 版 12
  bool busy = parts[2] == "1";
  bool measuringAny = parts[1] != "-";
  int tenths[PHASE_COUNT];
  bool rising[PHASE_COUNT];
  for (int i = 0; i < PHASE_COUNT; ++i)
    if (!parsePhaseCurrent(parts[3 + i], tenths[i], rising[i])) return;
  bool changed = panelMode != parts[0][0] || measuring != measuringPhase || measuringDcNow != measuringDc || measuringAny != pcMeasuring || busy != pcBusy;
  for (int i = 0; i < PHASE_COUNT; ++i)
    changed = changed || tenths[i] != phaseTenthsMilliamps[i] || rising[i] != phaseRising[i];
  if (!changed) return;
  // 通常モードになったら、操作の画面などにいても 1 画面目へ(通常モードの画面は 1 画面目だけ)。
  if (parts[0][0] == 'N' && panelMode != 'N') screen = HOME;
  panelMode = parts[0][0];
  measuringPhase = measuring;
  measuringDc = measuringDcNow;
  pcMeasuring = measuringAny;
  pcBusy = busy;
  for (int i = 0; i < PHASE_COUNT; ++i) {
    phaseTenthsMilliamps[i] = tenths[i];
    phaseRising[i] = rising[i];
  }
  updatePhaseLabels();
  dirty = true;
}

// ---- 電池 ---------------------------------------------------------------
// 残量は M5Unified が電池(2 セル)の電圧から出した値。電池が付いていないときは -1。
void readBattery() {
  int level = -1, millivolts = 0;
  bool charging = false;
  int raw = M5.Power.getBatteryVoltage();
  // 2 セルの電池ではありえない電圧(4.0〜6.0V)は読み違いとして捨て、前の値のままにする(版 7、2026-11-27)。
  // 実機のログで、8.39V(100%)と 4.03〜4.07V(0%)が 30 秒ごとに入れ替わり、画面の残量が 0% と 100% を行き来していた
  // (4.0V 台は 8.4V の約半分。2 セルの電池は空でも約 6V より下がらないので、4.0V 台は読み違い)。
  if (raw >= BATTERY_MIN_PRESENT_MV && raw < BATTERY_MIN_PLAUSIBLE_MV) return;
  // 電池を付けていない Tab5 は「付いている・約 1100mV・残量 0」と読めた(2026-11-13 実機)。2 セルの電池は空でも
  // BATTERY_MIN_PRESENT_MV を下回らないので、それ未満は電池なし(-1)にする(2026-11-17)。
  if (M5.Power.getBatteryPresence() != m5::battery_presence_t::absent && raw >= BATTERY_MIN_PRESENT_MV) {
    millivolts = raw;
    level = M5.Power.getBatteryLevel();
    if (level < 0) level = 0;
    if (level > 100) level = 100;
    charging = M5.Power.isCharging();
  }
  if (level != batteryLevel || charging != batteryCharging) dirty = true;
  batteryLevel = level;
  batteryMillivolts = millivolts;
  batteryCharging = charging;
}

void sendBattery(Path path) {
  char line[48];
  snprintf(line, sizeof(line), "BATT:%d:%d:%d", batteryLevel, batteryMillivolts, batteryCharging ? 1 : 0);
  writeLine(path, line);
}

// ---- 受信 ---------------------------------------------------------------
void handleLine(Path from, const String& line) {
  if (line == HELLO_REQUEST) {
    // 確認が届いた道が今の道になる(PC は両方あれば USB を選ぶ)。
    writeLine(from, HELLO_REPLY);
    if (currentPath != from) {
      currentPath = from;
      lostShown = false;
      // つながったときは下の帯に何も出さない(2026-11-25、人の指示)。つながっていることは上の帯で分かる。
      setMessage(MSG_INFO, "", "");
    }
    sendBattery(from);
    if (from == PATH_USB) {
      // Wi-Fi の切り分け用(2026-11-17)。PC は知らない行としてログに残すだけ。
      // 親機を始められたか / C6 の電源の切る・入れるの書き込みと読み返し / 始めるのにかかった ms / 起動からの ms
      char diag[96];
      snprintf(diag, sizeof(diag), "DIAG_WIFI:started=%d:pwr=%d%d%d:start_ms=%lu:up_ms=%lu",
               wifiStarted ? 1 : 0, wifiPowerOffOk ? 1 : 0, wifiPowerOnOk ? 1 : 0, wifiPowerReadback ? 1 : 0,
               wifiStartMs, millis());
      writeLine(from, diag);
    }
    reportedScreen = "";      // 確認のあとに今の画面の位置(HOME / SELECT / NOZZLE:)を送り直す
    dirty = true;
    return;
  }
  // 返事は今の道からだけ受け取る。
  if (from != currentPath) return;
  if (line.startsWith("LAST:")) {
    // 直前の記録(版 5)。LAST:M:<説明> / LAST:O:<説明> / LAST:。取消の確認を出しているときだけ描き直す。
    char kind = 0;
    String text;
    // LAST:X:<理由> は取消そのものを受け付けない(シリアル番号が入っていない。2026-11-27 人の指摘)。
    if (line.length() >= 7 && line.charAt(6) == ':' && (line.charAt(5) == 'M' || line.charAt(5) == 'O' || line.charAt(5) == 'X')) {
      kind = line.charAt(5);
      text = line.substring(7);
    }
    bool changed = !lastRecordKnown || kind != lastRecordKind || text != lastRecordText;
    bool wasMissing = serialMissingShown();
    char previousKind = lastRecordKind;
    lastRecordKnown = true;
    lastRecordKind = kind;
    lastRecordText = text;
    // 2026-12-04: ①②を飛ばした印は、番号が無くなったとき(完了・PC のアプリを開き直した)と、番号を入れ直したときに下ろす。
    // PC は番号を決めると取り消せる記録を空にする(LAST:)。取消・合わせ始めの取消を送った直後に空になったのはそのせいとみて除く。
    bool emptiedByUndo = undoSentOnce && millis() - undoSentAt < UNDO_LAST_WINDOW_MS;
    if (kind == 'X' || (kind == 0 && (previousKind == 'M' || previousKind == 'O') && !emptiedByUndo)) clearGatesSkipped();
    if (changed && screen == UNDO_CONFIRM) dirty = true;
    // 番号が入っていない画面(画面いっぱいの案内)に入る・抜けるとき(2026-12-01)。
    bool missing = serialMissingShown();
    if (missing != wasMissing) {
      if (missing) {
        screen = HOME;   // 番号が入ったら 1 画面目から始める
        movedMark = false;
        setMessage(MSG_INFO, "", "");
        // 版 27: 打ちかけの数字があれば(切れてつながり直したなど)数字の画面に戻す。確かめの画面は PC に聞き直すため数字の画面へ。
        serialEntry = serialDigits.length() ? SE_KEYPAD : SE_GUIDE;
      } else if (kind != 'X') {
        setMessage(MSG_OK, "シリアル番号が入りました", "測定を始められます");
      }
      dirty = true;
    }
    // 版 27: 番号が入ったら(Tab5 からでも PC からでも)打った数字を忘れ、次の番号は案内から。
    if (kind != 'X' && lastRecordKnown) {
      serialDigits = "";
      serialEntry = SE_GUIDE;
    }
    return;
  }
  if (line.startsWith("STATE:")) {
    handleState(line);
    return;
  }
  if (line.startsWith("SERIALASK:")) {
    // 版 27: 前に記録がある番号。SERIALASK:<番号>:<今までの記録の文>。送った SERIAL: の返事なので返事待ちを下ろし、確かめの画面へ。
    String rest = line.substring(10);
    int colon = rest.indexOf(':');
    if (pendingLine.startsWith("SERIAL:")) pendingLine = "";
    if (colon <= 0 || !serialMissingShown()) return;
    serialAskNumber = rest.substring(0, colon);
    serialAskText = rest.substring(colon + 1);
    serialEntry = SE_ASK;
    setMessage(MSG_INFO, "", "");
    dirty = true;
    return;
  }
  if (line.startsWith("NOZZLECHECK:") && line.length() == 15 && line.charAt(13) == ':') {
    // 今の番号のノズルを確かめたか(版 10)。両方済んだら、確認の画面から今までの 1 画面目に変わる。
    bool p = line.charAt(12) == '1', r = line.charAt(14) == '1';
    if (p == nozzleCheckedP && r == nozzleCheckedR) return;
    bool wasDone = nozzleChecksDone();
    nozzleCheckedP = p;
    nozzleCheckedR = r;
    if (!nozzleChecksDone()) flowGateChosen = false;   // 2026-12-03: ①が最初からになったら、②へ進むかを選び直す
    if (wasDone && !nozzleChecksDone()) clearGatesSkipped();   // 2026-12-04: ①が最初からになったら、飛ばした印も下ろす
    // 版 14: 済んだら次は最大流量の確認(②)。2026-12-03: ②へは「最大流量の確認へ進む」を押してから(それまで位置再確認を選べる)。
    // 2026-12-04: ①②を飛ばしたあと(再調整からノズルを合わせて①が済んだ)は、②の画面は出ないので「再調整」の案内にする。
    if (!wasDone && nozzleChecksDone() && panelMode == 'L')
      setMessage(MSG_OK, "ノズルの確認が済みました", maxFlowChecked || gatesSkipped ? "「再調整」から着磁・減磁・スペーサーに進めます"
                                                                     : "確かめ直すなら P 側・R 側を、よければ「最大流量の確認へ進む」を押してください");
    // 版 11: 減磁したとき(2026-12-01 から着磁・スペーサーも。番号を決め直したときも)は PC が確認を最初からにする。1 画面目は確認の画面になる。
    // 完了のあと(番号が無い。LAST:X:)は番号の案内が先に出るので、ここでは知らせない。
    // 版 17: 操作の画面にいるとき(ちょんちょんの「合わせられない」のあと、次の操作を選んでいる)は、
    // 「次の操作を選んでください」を消さない(①からやり直すことはそちらにも書いてある)。
    // 版 19: 手直しを始めたとき(PC は①を最初からにする)も、手直しの知らせを消さない。
    else if (wasDone && !nozzleChecksDone() && panelMode == 'L' && lastRecordKind != 'X' && screen != OPS && !reworking)
      setMessage(MSG_INFO, "ノズルの確認からです", "着磁・減磁・スペーサーのあとは、ノズルの位置を P 側・R 側とも確かめ直してください");
    dirty = true;
    return;
  }
  if (line.startsWith("MAXFLOWCHECK:") && line.length() == 14) {
    // 最大流量の確認が済んだか(版 14)。済むと②から今までの 1 画面目に変わる(結果の画面を閉じたとき)。
    bool done = line.charAt(13) == '1';
    if (done == maxFlowChecked) return;
    maxFlowChecked = done;
    dirty = true;
    return;
  }
  if (line.startsWith("REWORK:") && line.length() == 8) {
    // 手順外の手直しの途中か(版 19)。1 のあいだ 1 画面目に帯と「手直しを終えた」を出す。
    bool now = line.charAt(7) == '1';
    if (now == reworking) return;
    reworking = now;
    dirty = true;
    return;
  }
  if (line.startsWith("JUDGEOK:") && line.length() >= 10 && line.charAt(9) == ':') {
    // 完了の前の判定が合格か(版 23)。JUDGEOK:<0|1>:<そろっていない項目の文>。完了ボタンの文字と確認の画面に出す。
    bool ok = line.charAt(8) == '1';
    String missing = line.substring(10);
    if (ok == judgeOk && missing == judgeMissing) return;
    judgeOk = ok;
    judgeMissing = missing;
    if (screen == HOME || screen == DONE_CONFIRM) dirty = true;
    return;
  }
  if (line.startsWith("ADVICE:")) {
    // 次の操作の指示(版 25)。ADVICE:<1 行目>|<2 行目>。| が無ければ 1 行目だけ。
    String rest = line.substring(7);
    int bar = rest.indexOf('|');
    String title = bar < 0 ? rest : rest.substring(0, bar);
    String detail = bar < 0 ? String("") : rest.substring(bar + 1);
    if (title == adviceTitle && detail == adviceDetail) return;
    adviceTitle = title;
    adviceDetail = detail;
    if (footerShown()) dirty = true;
    return;
  }
  if (line.startsWith("MAXFLOWLIVE:")) {
    // ②で今の測定の間に読んだ最大流量(版 21)。MAXFLOWLIVE:<PC>;<CR>。項目は「-」か <H|M|L|N>|<短い文>。形が違えば無視する。
    String rest = line.substring(12);
    int semi = rest.indexOf(';');
    if (semi < 0) return;
    String items[2] = {rest.substring(0, semi), rest.substring(semi + 1)};
    for (int i = 0; i < 2; ++i) {
      const String& item = items[i];
      bool none = item == "-";
      bool ok = none || (item.length() >= 2 && item.charAt(1) == '|' &&
                         (item[0] == 'H' || item[0] == 'M' || item[0] == 'L' || item[0] == 'N'));
      if (!ok) return;
    }
    bool changed = false;
    for (int i = 0; i < 2; ++i) {
      char level = items[i] == "-" ? '-' : items[i][0];
      String text = level == '-' ? String("") : items[i].substring(2);
      if (level == flowLiveLevels[i] && text == flowLiveTexts[i]) continue;
      flowLiveLevels[i] = level;
      flowLiveTexts[i] = text;
      changed = true;
      if (!maxFlowGateShown()) continue;
      const char* name = i == 0 ? "PC" : "CR";
      if (level == 'N')
        setMessage(MSG_WARN, String(name) + " の最大流量を読めません：" + text, "流路を確かめてください。次の周期（約 50 秒後）にまた読みます");
      else if (level != '-')
        setMessage(MSG_OK, String(name) + " の最大流量：" + text + "（" + (level == 'H' ? "高い" : level == 'M' ? "合う" : "低い") + "）",
                   flowLiveLevels[0] != '-' && flowLiveLevels[0] != 'N' && flowLiveLevels[1] != '-' && flowLiveLevels[1] != 'N'
                       ? "両方そろいました。「最大流量を確認した」を押してください"
                       : String("続けて ") + (i == 0 ? "CR" : "PC") + " の位相2 を測ってください");
    }
    if (changed) dirty = true;
    return;
  }
  if (line.startsWith("MAXFLOW:")) {
    // 最大流量の確認の結果(版 14)。3 つの欄を ; で分ける。形が違えば知らせだけ出す。
    String parts[3];
    String rest = line.substring(8);
    int count = 0;
    while (count < 3) {
      int semi = rest.indexOf(';');
      if (semi < 0) { parts[count++] = rest; break; }
      parts[count++] = rest.substring(0, semi);
      rest = rest.substring(semi + 1);
    }
    bool ok = count == 3;
    for (int i = 0; i < 2 && ok; ++i)
      ok = parts[i].length() >= 2 && parts[i].charAt(1) == '|' &&
           (parts[i][0] == 'H' || parts[i][0] == 'M' || parts[i][0] == 'L' || parts[i][0] == 'N');
    if (!ok) {
      setMessage(MSG_ERROR, "最大流量の結果を読めませんでした", "PC のアプリのログを見てください");
      return;
    }
    for (int i = 0; i < 2; ++i) {
      flowLevels[i] = parts[i][0];
      flowTexts[i] = parts[i].substring(2);
    }
    flowRange = parts[2];
    if (!serialMissingShown()) screen = FLOW_RESULT;
    setMessage(MSG_OK, "最大流量の確認を記録しました", "「閉じる」のあと「再調整」から着磁・減磁・スペーサーに進めます");
    dirty = true;
    return;
  }
  if (line == "GOTO:DEMAG:TAP") {
    // ちょんちょんの「合わせた」を取り消したので、ちょんちょんの画面へ戻る(版 11)。
    screen = TAP;
    dirty = true;
    return;
  }
  if (line.startsWith("GOTO:NOZZLE:") && line.length() == 13 && (line.charAt(12) == 'P' || line.charAt(12) == 'R')) {
    // 「合わせた」を取り消したので、合わせている画面へ戻る(版 6)。
    side = line.charAt(12);
    screen = NOZZLE;
    dirty = true;
    return;
  }
  if (line.startsWith("JUDGE:")) {
    // 判定の結果(版 13)。6 つの欄を ; で分ける。形が違えば知らせだけ出す。
    String parts[6];
    String rest = line.substring(6);
    int count = 0;
    while (count < 6) {
      int semi = rest.indexOf(';');
      if (semi < 0) { parts[count++] = rest; break; }
      parts[count++] = rest.substring(0, semi);
      rest = rest.substring(semi + 1);
    }
    bool ok = count == 6;
    for (int i = 0; i < 4 && ok; ++i)
      ok = parts[i].length() >= 2 && parts[i].charAt(1) == '|' && (parts[i][0] == 'O' || parts[i][0] == 'X' || parts[i][0] == 'N');
    if (!ok) {
      setMessage(MSG_ERROR, "判定の結果を読めませんでした", "PC のアプリのログを見てください");
      return;
    }
    for (int i = 0; i < 4; ++i) {
      judgeMarks[i] = parts[i][0];
      judgeTexts[i] = parts[i].substring(2);
    }
    judgeRanges[0] = parts[4];
    judgeRanges[1] = parts[5];
    if (!serialMissingShown()) screen = RESULT;
    setMessage(MSG_INFO, "", "");
    dirty = true;
    return;
  }
  if (line.startsWith("MSG:") && line.length() >= 6 && line.charAt(5) == ':') {
    // 後から分かった知らせ(版 6。測り始められなかった、など)。
    char kind = line.charAt(4);
    setMessage(kind == 'E' ? MSG_ERROR : kind == 'W' ? MSG_WARN : MSG_INFO, line.substring(6), "");
    return;
  }
  if (line.startsWith("ACK:")) {
    String target = line.substring(4);
    if (target == pendingLine) pendingLine = "";
    if (quietReply(target)) {
      setMessage(MSG_INFO, "", "");
      return;
    }
    if (target == "JUDGE") {
      // 版 13: 受け付けられた。結果(JUDGE:)が届くまで数秒かかる(止めて保存してから読むため)。
      setMessage(MSG_INFO, "判定しています…", "測定を止めて保存し、波形を読んでいます");
      return;
    }
    if (target == "PAUSE") {
      // 版 18: 画面は変えずに、止めたことと続け方を言う。
      setMessage(MSG_WARN, "一時停止しました（測定と指令信号を止めました）", "続けるときは発振器のボタンを押してください");
      return;
    }
    if (target == "ACT:MAXFLOW:DONE") {
      // 版 14: 受け付けられた。結果(MAXFLOW:)が届くまで数秒かかる。
      setMessage(MSG_INFO, "最大流量を記録しています…", "測定を止めて保存し、測っている間に読んだ値を台帳に書いています");   // 版 21
      return;
    }
    // 版 19: 手順外の手直し。PC の REWORK: を待たずに切り替える(続いて届く NOZZLECHECK:0:0 で「ノズルの確認からです」を
    // 出さないため。PC は 1 秒ごとに REWORK: を送るので、食い違っても揃う)。
    if (target.startsWith("ACT:REWORK:START")) {
      reworking = true;
      setMessage(MSG_WARN, "手直しを始めました（中身は記録しません）",
                 "測ると「手直し中」として残ります。終えたら「手直しを終えた」を押してください");
      return;
    }
    // 版 26: 波形がおかしい。PC は波形異常の行と手直しの始めを書いた(手直し中)。
    if (target.startsWith("ACT:WAVEBAD:")) {
      reworking = true;
      setMessage(MSG_WARN, "波形異常を記録し、手直しを始めました",
                 "この判定は合格に数えません。終えたら「手直しを終えた」を押してください");
      return;
    }
    // 版 27: 番号を決めた。続いて届く LAST:(番号なしでなくなる)で 1 画面目へ移り、「シリアル番号が入りました」を出す。
    if (target.startsWith("SERIAL:")) {
      setMessage(MSG_OK, "シリアル番号を決めました", "");
      return;
    }
    if (target.startsWith("ACT:REWORK:DONE")) {
      reworking = false;
      clearGatesSkipped();   // 2026-12-04: PC は①を最初からにする。①②を飛ばした印も下ろす
      setMessage(MSG_OK, "記録しました：手直しを終えました", "ノズルの確認（①）から始めてください");
      return;
    }
    // 版 16: 「合わせられない」のあとは操作の画面にいるので、次に何を選ぶかを言う。
    // ノズルの確認が済む前に着磁・減磁・スペーサーを記録したとき(「合わせられない」のあと)は、PC の NOZZLECHECK: で
    // 「確認からです」が出ないので、ここで言う。済んだあとは、続いて届く NOZZLECHECK:0:0 で今までどおり知らせる。
    // 版 17: ちょんちょんの「合わせられない」も同じ(ちょんちょんはしたので、PC は①を最初からにしている)。
    bool failed = (target.startsWith("ACT:NOZZLE:") || target.startsWith("ACT:DEMAG:TAP:")) && target.indexOf(":FAIL") > 0;
    bool resetsChecks = target.startsWith("ACT:MAG") || target.startsWith("ACT:DEMAG:FULL") ||
                        target.startsWith("ACT:DEMAG:TAP:DONE") || target.startsWith("ACT:SPACER:");
    // 2026-12-04: 着磁・減磁・スペーサー(ちょんちょんの「合わせられない」も)を記録したら、PC は①を最初からにする。
    // ①②を飛ばした印も下ろす(飛ばすのはその 1 回だけ。人の選択)。
    if (resetsChecks || target.startsWith("ACT:DEMAG:TAP:FAIL")) clearGatesSkipped();
    String detail = failed ? "着磁・減磁・スペーサーから次の操作を選んでください（記録するとノズルの確認（①）からやり直し）"
                  : resetsChecks && panelMode == 'L' && !nozzleChecksDone() ? "ノズルの確認（①）を P 側・R 側ともやり直してください" : "";
    setMessage(MSG_OK, ((target.startsWith("ACT:NOZZLE:") || target.startsWith("ACT:DEMAG:")) && target.endsWith(":CANCEL") ?"取り消しました：" : "記録しました：") + describe(target),
               detail);
    return;
  }
  if (line.startsWith("NAK:")) {
    String target = pendingLine;
    pendingLine = "";
    // 合わせ始めを断られたら、操作の画面へ戻す(合わせている画面のまま測らないように。版 6)。
    // 版 10: 両方を確かめる前は確認の画面へ。
    if (target.startsWith("ACT:NOZZLE:") && target.indexOf(":START") > 0 && screen == NOZZLE) screen = nozzleReturnScreen();
    // 版 11: ちょんちょんの合わせ始めを断られたら、操作の画面へ戻す。
    if (target.startsWith("ACT:DEMAG:TAP:START") && screen == TAP) screen = OPS;
    // 版 16: 「合わせられない」を断られたら、ノズルの画面へ戻す(PC はまだ合わせている)。
    if (target.startsWith("ACT:NOZZLE:") && target.indexOf(":FAIL") > 0 && screen == OPS) screen = NOZZLE;
    // 版 17: ちょんちょんの「合わせられない」を断られたら、ちょんちょんの画面へ戻す。
    if (target.startsWith("ACT:DEMAG:TAP:FAIL") && screen == OPS) screen = TAP;
    // 「バルブを動かす」を断られたら(シリアル番号が入っていない、など)、1 画面目へ戻す(2026-11-27 人の指摘)。
    if (target == "VALVE" && screen == OPS) screen = HOME;
    // 版 24: 再調整の画面の「測り直す」を断られたら、1 画面目のまま(発振器のボタンで測り始められる)。
    // 版 27: 番号を断られたら数字の画面へ(確かめの画面の「はい」を断られたときも。打った数字は残す)。
    if (target.startsWith("SERIAL:") && serialEntry == SE_ASK) { serialEntry = SE_KEYPAD; dirty = true; }
    showRefusal(line.substring(4), target.length() ? "受け付けられませんでした" : "記録できませんでした");
    return;
  }
  // それ以外(Arduino 向けの AS100201_PING など)は無視する。
}

void feed(LineReader& reader, Path from, int c) {
  if (c == '\n') {
    if (!reader.overflow) {
      reader.line[reader.length] = '\0';
      handleLine(from, String(reader.line));
    }
    reader.length = 0;
    reader.overflow = false;
  } else if (c == '\r') {
    return;
  } else if (reader.length < sizeof(reader.line) - 1) {
    reader.line[reader.length++] = (char)c;
  } else {
    reader.overflow = true;   // 長すぎる行は捨てる
  }
}

void readUsb() {
  while (Serial.available() > 0) {
    int c = Serial.read();
    if (c < 0) break;
    feed(usbReader, PATH_USB, c);
  }
}

// 受けた TCP 接続に keepalive を付ける(WIFI_KEEPALIVE_* の説明)。付けられなくても接続は使う(今までの動きになるだけ)。
void enableKeepAlive(WiFiClient& client) {
  int fd = client.fd();
  if (fd < 0) return;
  int on = 1, idle = WIFI_KEEPALIVE_IDLE_S, interval = WIFI_KEEPALIVE_INTERVAL_S, count = WIFI_KEEPALIVE_COUNT;
  setsockopt(fd, SOL_SOCKET, SO_KEEPALIVE, &on, sizeof(on));
  setsockopt(fd, IPPROTO_TCP, TCP_KEEPIDLE, &idle, sizeof(idle));
  setsockopt(fd, IPPROTO_TCP, TCP_KEEPINTVL, &interval, sizeof(interval));
  setsockopt(fd, IPPROTO_TCP, TCP_KEEPCNT, &count, sizeof(count));
}

// 新しい TCP 接続を受け、届いた分を読む。新しい接続が来たら古い方を閉じる
// (PC が Wi-Fi の途切れのあとにつなぎ直したとき、古い接続が残っていることがある)。
void readWifi() {
  if (!wifiStarted) return;
  // 子機が離れて、親機につながる子機が 1 台もなくなったら、TCP の知らせを待たずに閉じる。
  if (stationLeft) {
    stationLeft = false;
    if (wifiClient && WiFi.softAPgetStationNum() == 0) dropWifiClient();
  }
  WiFiClient incoming = server.accept();
  if (incoming) {
    dropWifiClient();
    wifiClient = incoming;
    wifiClient.setNoDelay(true);
    enableKeepAlive(wifiClient);
    // 今の道が Wi-Fi なら、つなぎ直しの確認(PING)がすぐ来るまで今の道なしにする。
    if (currentPath == PATH_WIFI) {
      currentPath = PATH_NONE;
      dirty = true;
    }
  }
  while (wifiClientAlive() && wifiClient.available() > 0) {
    int c = wifiClient.read();
    if (c < 0) break;
    feed(wifiReader, PATH_WIFI, c);
  }
}

// 今の道が切れた。PC は自動でもう一方の道(つながっていれば)へ移る。
void pathLost(Path path) {
  currentPath = PATH_NONE;
  lostShown = true;
  // 版 25: 切れている間は古い指示を出さない(つながり直したら PC が 1 秒以内に送り直す)。
  adviceTitle = "";
  adviceDetail = "";
  const char* detail = path == PATH_USB
      ? "USB ケーブルを確かめてください（Wi-Fi がつながっていれば、PC が自動で切り替えます）"
      : "PC の Wi-Fi 子機が抜けていないか・距離を確かめてください（USB ケーブルを挿せば USB でつながります）";
  if (pendingLine.length()) {
    setStickyMessage(MSG_WARN, "PC と切れました：" + describe(pendingLine), "記録されたか PC のアプリの画面で確かめてください");
    pendingLine = "";
  } else {
    setStickyMessage(MSG_ERROR, String("PC と切れました（") + pathName(path) + "）", detail);
  }
  dirty = true;
}

// ---- 配置 ---------------------------------------------------------------
const int HEADER_H = 80;
const int FOOTER_H = 110;
const int GAP = 20;
// 上の帯の「一時停止」(版 18)。題名・電池の表示の右、接続の表示(右寄せ)の左。電池の表示はこの左に収まるよう縮める。
const int PAUSE_X = 520;
const int PAUSE_W = 180;
const int POWER_X = 280;
// ①ノズルの確認・②最大流量の確認の画面(2026-12-01 人の指摘): 題名 2 行の高さと、右の列の上の流れの表示の高さ。
const int GATE_TITLE_H = 100;
const int GATE_STEPS_H = 240;
const int GATE_STEP_GAP = 10;   // 流れの表示の段と段の間
const int GATE_STEP_H = (GATE_STEPS_H - GATE_STEP_GAP * 2) / 3;
// 手順外の手直しの途中の 1 画面目の上の帯の高さ(版 19)と、操作の画面の「手順外の手直しを始める」の高さ。
const int REWORK_BAND_H = 70;
const int REWORK_BUTTON_H = 100;
// 版 27: 数字の画面の右の列の上の、打った数字の表示の高さ。
const int SERIAL_DISPLAY_H = 150;

// 下の帯(知らせ)を出すか。スペーサーの厚さのページは厚さが多くて窮屈なので出さず、その高さを厚さのボタンに使う
// (2026-11-25、人の指示)。このページのボタン(タブ・厚さ)は PC に何も送らないので、知らせは次の差のページで見られる。
// 版 27: 番号の案内の画面は画面いっぱいに出すので帯は出さない。数字の画面・確かめの画面は出す(断られた理由を出すため)。
bool footerShown() {
  if (serialMissingShown()) return serialEntry != SE_GUIDE;
  return screen != SPACER_PICK;
}

// シリアル番号が入っていない間は、ボタンを出さずに画面いっぱいに「番号を入れてください」を出す
// (2026-12-01 人の指摘。押したあとに下の帯へ出る断りに気づくまで時間がかかった)。
// 番号が無い間は PC が測定・操作・取消を全部断るので、ボタンを消しても困らない。PC が 1 秒ごとに送る LAST:X: で分かる
// (PC とのやり取りは変えないので版は 7 のまま)。測っている間・通常モード・PC とつながっていない間は出さない。
// 合わせる画面(ノズル・ちょんちょん)でも出す(2026-12-01 人の指摘。PC のアプリを開き直すと番号が空になり、合わせている
// 途中も覚えていないのに、Tab5 が合わせる画面のままだと案内が出なかった)。出すときは loop() が 1 画面目に戻す。
bool serialMissingShown() {
  return panelMode == 'L' && currentPath != PATH_NONE && lastRecordKnown && lastRecordKind == 'X' &&
         measuringPhase < 0 && !pcMeasuring;
}

// 番号が無い間は、どの画面にいても 1 画面目に戻す(2026-12-01 人の指摘)。案内の画面のまま操作の画面などに残ると、
// PC に SELECT を送り続けて PC が「選択中」として番号を入れさせず、ボタンも無いので抜けられなかった(13:32 の行き詰まり)。
// 画面が移ったあとで番号が空だと分かったとき(LAST: の受け取りの外で変わったとき)も拾えるよう、毎周回確かめる。
void returnHomeWhileSerialMissing() {
  if (!serialMissingShown() || screen == HOME) return;
  screen = HOME;
  movedMark = false;
  pressedIndex = -1;
  dirty = true;
}

// 版 11: 波形を見ながら合わせる画面(ノズル・ちょんちょん)。測定でき、暗くせず、「戻る」は合わせ始めを取り消す行を送る。
bool aligningScreen() {
  return screen == NOZZLE || screen == TAP;
}

// 版 10: ノズルの P 側・R 側の両方を確かめたか。
bool nozzleChecksDone() {
  return nozzleCheckedP && nozzleCheckedR;
}

// 版 10: 1 画面目の代わりにノズルの確認の画面を出すか(学習モードで、両方を確かめるまで)。
// 版 19: 手順外の手直しの途中は出さない(手直しの 1 画面目を出す)。
// 2026-12-03(人の要望): 両方済んでも、②がまだで「最大流量の確認へ進む」を押すまでは出す(位置再確認か②かを選ぶ)。
// 2026-12-04(人の要望と選択): 右上の「③」の枠から①②を飛ばしたら出さない(gatesSkipped)。
bool nozzleGateShown() {
  return panelMode == 'L' && screen == HOME && (!nozzleChecksDone() || (!maxFlowChecked && !flowGateChosen)) &&
         !serialMissingShown() && !reworking && !gatesSkipped;
}

// 2026-12-04: ①②を飛ばした印を下ろす(次に 1 画面目を出すとき、①から。①が済んでいて②がまだなら①の選ぶ画面から)。
void clearGatesSkipped() {
  if (!gatesSkipped) return;
  gatesSkipped = false;
  dirty = true;
}

// 版 14: 1 画面目の代わりに最大流量の確認(②)を出すか(学習モードで、①が両方済み、②がまだのとき)。
// 2026-12-03: ①の画面で「最大流量の確認へ進む」を押してから(flowGateChosen)。
bool maxFlowGateShown() {
  return panelMode == 'L' && screen == HOME && nozzleChecksDone() && !maxFlowChecked && flowGateChosen && !serialMissingShown() &&
         !reworking && !gatesSkipped;   // 2026-12-04: ①②を飛ばしたら出さない
}

// 版 21: ②で、その側(0 PC・1 CR)の最大流量を読めたか(済み)。
bool flowLiveDone(int i) {
  return flowLiveLevels[i] == 'H' || flowLiveLevels[i] == 'M' || flowLiveLevels[i] == 'L';
}

// 版 21: ②の済みのボタンか(押せず、値と高い・合う・低いの色で出す)。済みでなければ -1、済みなら側の番号。
int flowLiveDoneSide(const Button& b) {
  if (b.id != B_PHASE || !maxFlowGateShown()) return -1;
  for (int i = 0; i < 2; ++i)
    if (b.value == FLOW_PHASES[i] && flowLiveDone(i)) return i;
  return -1;
}

// 版 19: 手順外の手直しの途中の 1 画面目(上に帯、「バルブを動かす」の所に「手直しを終えた」、完了は押せない)。
bool reworkHomeShown() {
  return panelMode == 'L' && screen == HOME && reworking && !serialMissingShown();
}

// 版 14: 判定・最大流量の「確認した」で読む測定があるか(測っている、または直前の記録が止めた測定)。
// 人の要望(2026-12-01): 測定停止で止めた波形も判定したい(それまでは測っている間だけ押せた)。
bool measurementReadable() {
  return pcMeasuring || (lastRecordKnown && lastRecordKind == 'M');
}

// 版 10: ノズルの画面から戻る先(確かめる前は確認の画面 = 1 画面目、済んだあとは操作の画面)。
// 2026-12-03: ①で両方済んだあとの位置再確認(②へ進む前)からは①へ戻る。
// 2026-12-04: ①②を飛ばしたあと(再調整からノズルへ)は、②が済んだあとと同じく操作の画面へ。
Screen nozzleReturnScreen() {
  return gatesSkipped || (nozzleChecksDone() && (maxFlowChecked || flowGateChosen)) ? OPS : HOME;
}

void addButton(int x, int y, int w, int h, ButtonId id, const char* label, uint16_t color, bool selected = false, int value = -1) {
  if (buttonCount >= MAX_BUTTONS) return;
  buttons[buttonCount++] = {(int16_t)x, (int16_t)y, (int16_t)w, (int16_t)h, id, label, color, selected, (int8_t)value};
}

// 発振器の 6 つを、上の段に PC の 3 つ、下の段に CR の 3 つで並べる(版 8。版 6・7 は横 1 列に 4 つ)。
// h は 1 段の高さ。PC は青、CR は紫(仮。操作の青と同じ画面には出ない)。
// columns: 横に並べる数(版 12。ちょんちょんの画面は右に DC の列を足すので 4。DC のボタンは呼び出し側が置く)。
void addPhaseButtons(int x, int y, int w, int h, int columns = PHASE_PER_SIDE) {
  int cw = (w - GAP * (columns - 1)) / columns;
  for (int i = 0; i < PHASE_COUNT; ++i) {
    int row = i / PHASE_PER_SIDE, col = i % PHASE_PER_SIDE;
    addButton(x + (cw + GAP) * col, y + (h + GAP) * row, cw, h, B_PHASE, phaseLabels[i], row == 0 ? C_PC : C_CR, false, i);
  }
}

// 発振器 6 つを 4 列の幅で並べ、右の列に DC のボタン(上の PC の段に DC+5V、下の CR の段に DC-5V)を置く。
// 版 12 のちょんちょんの画面の並び。版 14〜20 は最大流量の確認(②)でも使った(版 21 で②は位相2 の 2 つだけ)。
void addPhaseAndDcButtons(int y, int leftW, int ch) {
  const int columns = PHASE_PER_SIDE + 1;
  addPhaseButtons(GAP, y, leftW, ch, columns);
  int dcw = (leftW - GAP * (columns - 1)) / columns;
  int dcx = GAP + (dcw + GAP) * PHASE_PER_SIDE;
  addButton(dcx, y, leftW - (dcx - GAP), ch, B_DC, DC_LABELS[0], C_PC, false, 0);
  addButton(dcx, y + ch + GAP, leftW - (dcx - GAP), ch, B_DC, DC_LABELS[1], C_CR, false, 1);
}

// 画面ごとのボタンを並べる。左に選ぶもの、右の列に完了・取消(1 画面目)または戻る(ほかの画面)。
void layoutButtons() {
  buttonCount = 0;
  const int W = M5.Display.width();
  const int H = M5.Display.height();
  const int top = HEADER_H + GAP;
  const int bottom = footerShown() ? H - FOOTER_H - GAP : H - GAP;
  const int rightW = 300;
  const int rightX = W - GAP - rightW;
  const int leftW = rightX - GAP - GAP;   // 左の領域の幅

  // 番号が入るまでほかのボタンを出さない(2026-12-01)。版 27: 数字の画面・確かめの画面のボタンだけ出す。
  if (serialMissingShown()) {
    if (serialEntry == SE_KEYPAD) {
      // 左に電卓の並び(4 段 3 列)。右の列の上は打った数字の表示(drawSerialKeypad が描く。ボタンではない)、その下に決定・戻る。
      static const int KEYS[12] = {7, 8, 9, 4, 5, 6, 1, 2, 3, -1, 0, -2};   // -1 消す、-2 全部消す
      static const char* const DIGIT_LABELS[10] = {"0", "1", "2", "3", "4", "5", "6", "7", "8", "9"};
      const int keyGap = 12;
      int kw = (leftW - keyGap * 2) / 3;
      int kh = (bottom - top - keyGap * 3) / 4;
      for (int i = 0; i < 12; ++i) {
        int x = GAP + (kw + keyGap) * (i % 3), y = top + (kh + keyGap) * (i / 3);
        int k = KEYS[i];
        if (k >= 0) addButton(x, y, kw, kh, B_KEY_DIGIT, DIGIT_LABELS[k], C_UNSELECTED, false, k);
        else if (k == -1) addButton(x, y, kw, kh, B_KEY_DEL, "消す", C_BACK);
        else addButton(x, y, kw, kh, B_KEY_CLEAR, "全部消す", C_BACK);
      }
      const int displayH = SERIAL_DISPLAY_H;
      const int backH = 110;
      int decideTop = top + displayH + GAP;
      int backTop = bottom - backH;
      addButton(rightX, decideTop, rightW, backTop - GAP - decideTop, B_SERIAL_DECIDE, "決定", C_DONE);
      addButton(rightX, backTop, rightW, backH, B_BACK, "戻る", C_BACK);
    } else if (serialEntry == SE_ASK) {
      // 前に記録がある番号の確かめ。下の段に「はい、続きにする」「いいえ、入れ直す」(取消の確認と同じ大きさ)。
      int cw = (W - GAP * 3) / 2;
      int h = 220;
      addButton(GAP, bottom - h, cw, h, B_SERIAL_YES, "はい、続きにする", C_DONE);
      addButton(GAP + cw + GAP, bottom - h, cw, h, B_SERIAL_NO, "いいえ、入れ直す", C_BACK);
    }
    return;
  }
  // 版 18: 上の帯の「一時停止」。学習モードの全部の画面(通常モードは大きな「測定停止」があるので出さない)。
  if (panelMode == 'L') addButton(PAUSE_X, 8, PAUSE_W, HEADER_H - 16, B_PAUSE, "一時停止", C_UNDO);
  if (screen == HOME && panelMode == 'N') {
    // 通常モード(版 6): 上の 2 段に発振器(版 8 で PC の段と CR の段)、下の段に横長の「測定停止」。完了・取消・バルブを動かすは置かない。
    int ch = (bottom - top - GAP * 2) / 3;
    addPhaseButtons(GAP, top, W - GAP * 2, ch);
    addButton(GAP, top + (ch + GAP) * 2, W - GAP * 2, ch, B_STOP, "測定停止", C_YES);
    return;
  }
  if (nozzleGateShown()) {
    // ノズルの確認の画面(版 10): 題名の下に P 側・R 側の 2 つ。確かめた側は緑で「確認済み」(もう一度押して確かめ直せる)。
    // 右の列は取消だけ(直前の確認を取り消す)。完了は置かない(人の決定)。
    // 2026-12-01(人の指摘「なぜこの画面に来たか分からない」): 題名を 2 行にし、右の列の上に流れの表示(drawGateSteps)。
    // 2026-12-02 に右に「減磁が要るとき」を足したが、版 16 でなくした(ノズルの画面の「合わせられない」から操作を選ぶ)。
    // 2026-12-03(人の要望と選択): 両方済んでも自動で②へ進まない。済んだ側は「ノズル位置再確認」(押すとその側のノズルの画面)、
    // 両方済んだら下の段に「最大流量の確認へ進む」(押すと②)。
    const int contentTop = top + GATE_TITLE_H;
    int cw = (leftW - GAP) / 2;
    bool both = nozzleChecksDone();
    int h = both ? (bottom - contentTop - GAP * 2) / 3 * 2 + GAP : bottom - contentTop;
    addButton(GAP, contentTop, cw, h, B_NOZ_P, nozzleCheckedP ? "P 側 確認済み\nノズル位置再確認" : "ノズル P 側\nの確認",
              nozzleCheckedP ? C_DONE : C_OP);
    addButton(GAP + cw + GAP, contentTop, cw, h, B_NOZ_R, nozzleCheckedR ? "R 側 確認済み\nノズル位置再確認" : "ノズル R 側\nの確認",
              nozzleCheckedR ? C_DONE : C_OP);
    if (both) addButton(GAP, contentTop + h + GAP, leftW, bottom - contentTop - h - GAP, B_TO_FLOW, "最大流量の確認へ進む", C_OP);
    addButton(rightX, top + (GATE_STEP_H + GATE_STEP_GAP) * 2, rightW, GATE_STEP_H, B_SKIP_GATES, "③ 操作を選ぶ", C_UNSELECTED);   // 2026-12-04
    addButton(rightX, top + GATE_STEPS_H + GAP, rightW, bottom - top - GATE_STEPS_H - GAP, B_UNDO, "取消", C_UNDO);
    return;
  }
  if (maxFlowGateShown()) {
    // 最大流量の確認の画面(版 14)。PC → CR を線を消さずに測り、「確認した」で記録する。右の列は上に流れの表示、下に取消(①と同じ)。
    // 版 21(人の案): 上の大きな段に PC の位相2・CR の位相2 の 2 つだけ(版 14〜20 は位相1〜3 と DC±5V)。読めた側は「済み」で
    // 値を出して押せなくする。下の段は「確認した」(両方済んでから)と「測り直す」。
    const int contentTop = top + GATE_TITLE_H;
    int ch = (bottom - contentTop - GAP * 2) / 3;
    int bigH = ch * 2 + GAP;
    int y2 = contentTop + bigH + GAP;
    int cw = (leftW - GAP) / 2;
    for (int i = 0; i < 2; ++i) {
      int p = FLOW_PHASES[i];
      const char* name = i == 0 ? "PC" : "CR";
      if (flowLiveDone(i)) {
        char level = flowLiveLevels[i];
        snprintf(flowLiveLabels[i], sizeof(flowLiveLabels[i]), "%s 済み・%s\n%s", name,
                 level == 'H' ? "高い" : level == 'M' ? "合う" : "低い", flowLiveTexts[i].c_str());
      } else {
        // まだのときは「PC 位相2」と電流(例 +24.5mA↑。phaseLabels の 2 行目)。
        const char* nl = strchr(phaseLabels[p], '\n');
        snprintf(flowLiveLabels[i], sizeof(flowLiveLabels[i]), "%s 位相2\n%s", name, nl ? nl + 1 : "");
      }
      addButton(GAP + (cw + GAP) * i, contentTop, cw, bigH, B_PHASE, flowLiveLabels[i], i == 0 ? C_PC : C_CR, false, p);
    }
    addButton(GAP, y2, cw, ch, B_FLOW_DONE, "最大流量を\n確認した", C_DONE);
    addButton(GAP + cw + GAP, y2, leftW - cw - GAP, ch, B_REMEASURE, "測り直す", C_BACK);
    addButton(rightX, top + (GATE_STEP_H + GATE_STEP_GAP) * 2, rightW, GATE_STEP_H, B_SKIP_GATES, "③ 操作を選ぶ", C_UNSELECTED);   // 2026-12-04
    addButton(rightX, top + GATE_STEPS_H + GAP, rightW, bottom - top - GATE_STEPS_H - GAP, B_UNDO, "取消", C_UNDO);
    return;
  }
  if (screen == HOME) {
    // 学習モードの 1 画面目(版 6): 上の段に発振器の 4 つ、下の段に横長の「バルブを動かす」。右の列は上が完了、下が取消。
    // 版 7: 下の段の右に「測定停止」(測っている間だけ押せる。止めて保存し、1 画面目のまま。2026-11-27 人の決定)。
    // 版 8: 発振器を PC の段と CR の段の 2 段にし、「バルブを動かす」「測定停止」は 3 段目。右の列は今までどおり上下に 2 つ。
    // 版 19: 手順外の手直しの途中は、上に帯(drawReworkBand)を出して全体を下げ、「バルブを動かす」の所を「手直しを終えた」にする。
    bool rework = reworkHomeShown();
    const int homeTop = rework ? top + REWORK_BAND_H : top;
    int ch = (bottom - homeTop - GAP * 2) / 3;
    addPhaseButtons(GAP, homeTop, leftW, ch);
    // 版 13: 「バルブを動かす」と「測定停止」の間に「判定」(測っている間だけ押せる)。
    const int stopW = 240;
    const int judgeW = 240;
    int y3 = homeTop + (ch + GAP) * 2;
    int valveW = leftW - stopW - judgeW - GAP * 2;
    if (rework) addButton(GAP, y3, valveW, ch, B_REWORK_DONE, "手直しを終えた", C_REWORK);
    else addButton(GAP, y3, valveW, ch, B_VALVE, "再調整", C_VALVE);   // 2026-12-03 人の指示で「バルブを動かす」から
    addButton(GAP + valveW + GAP, y3, judgeW, ch, B_JUDGE, "判定", C_DONE);
    addButton(GAP + leftW - stopW, y3, stopW, ch, B_STOP, "測定停止", C_YES);
    int rh = (bottom - homeTop - GAP) / 2;
    // 版 23: 判定が合格になっていなければ「判定 未」を添える(押すと確認の画面)。
    addButton(rightX, homeTop, rightW, rh, B_DONE, judgeOk ? "完了" : "完了\n（判定 未）", C_DONE);
    addButton(rightX, homeTop + rh + GAP, rightW, rh, B_UNDO, "取消", C_UNDO);
    return;
  }

  if (screen == RESULT && panelMode == 'L') {
    // 版 26: 判定の結果の画面の右の列は、上に「閉じる」、下に「波形がおかしい」(判定は〇でも、人が見て波形がおかしいとき)。
    const int waveH = 220;
    addButton(rightX, top, rightW, bottom - top - waveH - GAP, B_CLOSE, "閉じる", C_BACK);
    addButton(rightX, bottom - waveH, rightW, waveH, B_WAVE_BAD, "波形が\nおかしい", C_REWORK);
    return;
  }
  if (screen == RESULT || screen == FLOW_RESULT) {
    // 判定の結果の画面(版 13)・最大流量の確認の結果の画面(版 14): 表は drawResult / drawFlowResult が描く。右の列は「閉じる」だけ。
    addButton(rightX, top, rightW, bottom - top, B_CLOSE, "閉じる", C_BACK);
    return;
  }

  const int titleH = 70;
  const int contentTop = top + titleH;

  if (screen == WAVE_BAD) {
    // 版 26: 上の段で側(PC / CR / 両方。選ぶだけで送らない)、下の段で使えない値(押すと送って手直し中の 1 画面目へ)。
    // 側を選ぶまで下の段は押せない(buttonEnabled)。右の列は「戻る」(判定の結果の画面へ。何も送らない)。
    const int sideH = 130;
    const int sideTop = contentTop + 50;
    int sw = (leftW - GAP * 2) / 3;
    for (int i = 0; i < 3; ++i)
      addButton(GAP + (sw + GAP) * i, sideTop, sw, sideH, B_WAVE_SIDE, WAVE_SIDE_LABELS[i], C_UNSELECTED, waveSide == i, i);
    const int valueTop = sideTop + sideH + GAP + 60;
    for (int i = 0; i < 3; ++i)
      addButton(GAP + (sw + GAP) * i, valueTop, sw, bottom - valueTop, B_WAVE_VALUE, WAVE_VALUE_LABELS[i], C_REWORK, false, i);
    addButton(rightX, top, rightW, bottom - top, B_BACK, "戻る", C_BACK);
    return;
  }

  if (screen == OPS) {
    // 操作の画面(版 6): 左の 3×2 は版 5 までの 1 画面目と同じ並び。右の列は上が戻る、下が「測定中に動かした」の印。
    // 版 19: 3×2 の下に横長の「手順外の手直しを始める」(3×2 は少し低くした)。
    int cw = (leftW - GAP * 2) / 3;
    int ch = (bottom - contentTop - REWORK_BUTTON_H - GAP * 2) / 2;
    int y2 = contentTop + ch + GAP;
    addButton(GAP, y2 + ch + GAP, leftW, REWORK_BUTTON_H, B_REWORK_START, "手順外の手直しを始める", C_REWORK);
    addButton(GAP, contentTop, cw, ch, B_MAG, "着磁", C_OP);
    addButton(GAP, y2, cw, ch, B_DEMAG, "減磁", C_OP);
    addButton(GAP + cw + GAP, contentTop, cw, ch, B_NOZ_P, "ノズル\nP 側", C_OP);
    addButton(GAP + cw + GAP, y2, cw, ch, B_NOZ_R, "ノズル\nR 側", C_OP);
    addButton(GAP + (cw + GAP) * 2, contentTop, cw, ch, B_SPC_P, "スペーサー\nP 側", C_OP);
    addButton(GAP + (cw + GAP) * 2, y2, cw, ch, B_SPC_R, "スペーサー\nR 側", C_OP);
    // 版 24: 右の列は「戻る」「測り直す」「測定中に動かした」の 3 つ(同じ高さ)。測り直すは止める前の位相で測り始めて 1 画面目へ。
    int rh = (bottom - top - GAP * 2) / 3;
    addButton(rightX, top, rightW, rh, B_BACK, "戻る", C_BACK);
    addButton(rightX, top + rh + GAP, rightW, rh, B_REMEASURE, "測り直す", C_BACK);
    addButton(rightX, top + (rh + GAP) * 2, rightW, bottom - top - (rh + GAP) * 2, B_MOVED, "測定中に\n動かした", C_UNSELECTED, movedMark);
    return;
  }

  if (screen == SPACER_PICK) {
    // 厚さのページは、右の列の上に外した・入れたの案内(drawSpacerPickGuide)を出すので、「戻る」はその下だけ(2026-12-02)。
    addButton(rightX, top + SPACER_GUIDE_H + GAP, rightW, bottom - top - SPACER_GUIDE_H - GAP, B_BACK, "戻る", C_BACK);
  } else {
    addButton(rightX, top, rightW, bottom - top, B_BACK, "戻る", C_BACK);
  }

  if (screen == NOZZLE) {
    // ノズルの画面(版 6): 上に発振器(版 8 で PC の段と CR の段)、下の段に横長の「合わせた」と「測り直す」。取消は置かない。
    int ch = (bottom - contentTop - GAP * 2) / 3;
    int y2 = contentTop + (ch + GAP) * 2;
    addPhaseButtons(GAP, contentTop, leftW, ch);
    // 版 9: 下の段は「合わせた」(動かした)・「見ただけ」(動かしていない)・「測り直す」。
    // 版 16: 「見ただけ」と「測り直す」の間に「合わせられない」(押すと操作の画面へ)。4 つを同じ幅で並べる。
    const int columns = 4;
    int cw = (leftW - GAP * (columns - 1)) / columns;
    addButton(GAP, y2, cw, ch, B_ALIGNED, side == 'P' ? "P 側を\n合わせた" : "R 側を\n合わせた", C_DONE);
    addButton(GAP + cw + GAP, y2, cw, ch, B_CHECKED, "見ただけ\n動かさない", C_VALVE);   // 版 16: 幅が狭くなったので括弧を外した
    addButton(GAP + (cw + GAP) * 2, y2, cw, ch, B_FAILED, "合わせ\nられない", C_UNDO);
    addButton(GAP + (cw + GAP) * 3, y2, leftW - (cw + GAP) * 3, ch, B_REMEASURE, "測り直す", C_BACK);
  } else if (screen == TAP) {
    // ちょんちょんの画面(版 11): ノズルの画面と同じ並び。発振器は PC も CR も押せる(減磁は両方に効く)。
    // 下の段は横長の「ちょんちょんで合わせた」(2 つ分)と「測り直す」。取消は置かない。
    int ch = (bottom - contentTop - GAP * 2) / 3;
    int y2 = contentTop + (ch + GAP) * 2;
    // 版 12: 発振器を 4 列の幅で並べ、右の列に DC のボタン(上の PC の段に DC+5V、下の CR の段に DC-5V。最大流量を見る)。
    addPhaseAndDcButtons(contentTop, leftW, ch);
    // 版 17: 「合わせた」と「測り直す」の間に「合わせられない」(押すと操作の画面へ)。3 つを同じ幅で並べる。
    int cw = (leftW - GAP * (PHASE_PER_SIDE - 1)) / PHASE_PER_SIDE;
    addButton(GAP, y2, cw, ch, B_TAP_DONE, "ちょんちょんで\n合わせた", C_DONE);
    addButton(GAP + cw + GAP, y2, cw, ch, B_TAP_FAILED, "合わせ\nられない", C_UNDO);
    addButton(GAP + (cw + GAP) * 2, y2, leftW - (cw + GAP) * 2, ch, B_REMEASURE, "測り直す", C_BACK);
  } else if (screen == DEMAG || screen == SPACER) {
    int cw = (leftW - GAP) / 2;
    int h = bottom - contentTop;
    if (screen == DEMAG) {
      addButton(GAP, contentTop, cw, h, B_FULL, "しっかり", C_OP);
      addButton(GAP + cw + GAP, contentTop, cw, h, B_TAP, "ちょんちょん", C_OP);
    } else {
      // 向きを選ぶと、厚さのページへ進む(まだ記録しない)。
      addButton(GAP, contentTop, cw, h, B_UP, "上げる", C_OP);
      addButton(GAP + cw + GAP, contentTop, cw, h, B_DOWN, "下げる", C_OP);
    }
  } else if (screen == SPACER_PICK) {
    // 上段: タブ(0.2・0.3 台 / 0.4 台 / 0.5 台〜)。下段: そのタブの厚さ。前回選んだ厚さは色を変える。
    // 題名は出さず(2026-11-19、人の決定)、タブを題名の位置から始めて厚さのボタンを高くする。
    // 版 15: 外した厚さ → 入れた厚さ の 2 ページ。タブの段の左の端に札「外した」「入れた」を出す(drawSpacerPickLabel)。
    // 色を変えるのは、外した厚さのページでは前回入れた厚さ、入れた厚さのページではいま選んだ外した厚さ(替える前と同じを選ばない目安)。
    const int tabH = 80;
    const int labelW = SPACER_PICK_LABEL_W;
    int tabW = (leftW - labelW - GAP * SPACER_TABS) / SPACER_TABS;
    for (int t = 0; t < SPACER_TABS; ++t)
      addButton(GAP + labelW + GAP + (tabW + GAP) * t, top, tabW, tabH, B_TAB, SPACER_TAB_LABELS[t], C_UNSELECTED, t == spacerTab, t);
    // 2026-12-02(人の指摘): 2 ページが同じ見た目で、外した厚さを選んだあと入れた厚さのページに変わったと気づきにくい。
    // 厚さのボタンの色をページで変える(外した: 黄土色、入れた: 青)。札・右の列の案内も同じ色。
    uint16_t pickColor = spacerPickRemoved ? C_PICK_OUT : C_OP;
    int marked = spacerPickRemoved ? spacerIndex : removedIndex;
    int count = 0;
    for (int i = 0; i < SPACER_COUNT; ++i) if (spacerTabOf(i) == spacerTab) ++count;
    const int gridGap = 12;
    int rows = (count + SPACER_COLUMNS - 1) / SPACER_COLUMNS;
    if (rows < 1) rows = 1;
    int gridTop = top + tabH + GAP;
    int cellW = (leftW - gridGap * (SPACER_COLUMNS - 1)) / SPACER_COLUMNS;
    int cellH = (bottom - gridTop - gridGap * (rows - 1)) / rows;
    int n = 0;
    for (int i = 0; i < SPACER_COUNT; ++i) {
      if (spacerTabOf(i) != spacerTab) continue;
      int col = n % SPACER_COLUMNS, row = n / SPACER_COLUMNS;
      addButton(GAP + (cellW + gridGap) * col, gridTop + (cellH + gridGap) * row, cellW, cellH,
                B_THICK, SPACER_THICKNESSES[i], pickColor, i == marked, i);
      ++n;
    }
  } else if (screen == SPACER_DIFF) {
    // 版 20: 版 3〜14 と同じ並び(人の指示)。上段: 表示との差(μm)。下段: 測っていない。入れる差は押すと記録。
    // 版 22: 外す差も同じ並び(外す方の色)。押すと入れる厚さのページへ(まだ送らない)。前に選んだ外す差は印を付ける。
    const int gridGap = 12;
    int cw = (leftW - gridGap * (SPACER_DIFF_COUNT - 1)) / SPACER_DIFF_COUNT;
    int h = 170;
    uint16_t diffColor = spacerDiffRemoved ? C_PICK_OUT : C_OP;
    for (int d = 0; d < SPACER_DIFF_COUNT; ++d)
      addButton(GAP + (cw + gridGap) * d, contentTop + 40, cw, h, B_DIFF, SPACER_DIFFS[d], diffColor,
                spacerDiffRemoved && removedDiffIndex == d, d);
    int naTop = contentTop + 40 + h + GAP;
    addButton(GAP, naTop, leftW, bottom - naTop, B_NOT_MEASURED, "測っていない", C_BACK);
  } else if (screen == SPACER_WARN) {
    // 向きと厚さが合わない(2026-12-03)。下の段に直し方。厚さが同じなら向きを直しても合わないので、選び直しの 2 つだけ。
    // このまま記録するボタンは置かない(人の選択)。右の列の「戻る」は入れた厚さのページへ。
    const int h = 200;
    const int y = bottom - h;
    bool canFlip = spacerThicknessCompare() != 0;
    int columns = canFlip ? 3 : 2;
    int cw = (leftW - GAP * (columns - 1)) / columns;
    int x = GAP;
    if (canFlip) {
      addButton(x, y, cw, h, B_SPC_FLIP, spacerUp ? "向きを\n「下げる」に直す" : "向きを\n「上げる」に直す", C_OP);
      x += cw + GAP;
    }
    addButton(x, y, cw, h, B_SPC_REPICK_REMOVED, "外す厚さから\n選び直す", C_PICK_OUT);
    x += cw + GAP;
    addButton(x, y, GAP + leftW - x, h, B_SPC_REPICK_INSERTED, "入れる厚さを\n選び直す", C_OP);
  } else if (screen == UNDO_CONFIRM) {
    int cw = (leftW - GAP) / 2;
    int h = 220;
    addButton(GAP, bottom - h, cw, h, B_YES, lastRecordKind == 'M' ? "はい、使わない" : "はい、取り消す", C_YES);
    addButton(GAP + cw + GAP, bottom - h, cw, h, B_NO, "いいえ", C_BACK);
  } else if (screen == SKIP_CONFIRM) {
    // 2026-12-04: ①②を飛ばすかの確かめ。「はい、③へ進む」で 1 画面目へ、「いいえ」と右の列の「戻る」は①②の画面へ(どれも送らない)。
    int cw = (leftW - GAP) / 2;
    int h = 220;
    addButton(GAP, bottom - h, cw, h, B_SKIP_YES, "はい、③へ進む", C_YES);
    addButton(GAP + cw + GAP, bottom - h, cw, h, B_NO, "いいえ", C_BACK);
  } else if (screen == DONE_CONFIRM) {
    // 版 23: 下の段に横長の「それでも完了する」。右の列の「戻る」は 1 画面目へ(何も送らない)。
    // 確認の画面を開いたあとに合格がそろったら(判定の結果が遅れて届いた)、そのまま「完了する」(DONE)。
    const int h = 150;
    addButton(GAP, bottom - h, leftW, h, B_FORCE_DONE, judgeOk ? "完了する" : "それでも完了する", judgeOk ? C_DONE : C_YES);
  }
}

// 押せるのは、PC の確認を受けていて、返事待ちでも PC の処理中でもないときだけ。戻る・いいえ・スペーサーの向き・タブ・厚さ・印は
// 送らない(次のページへ進むだけ)のでいつでも押せる。ただしノズルの画面の「戻る」は合わせ始めを取り消す行を送る(版 6)。
bool buttonEnabled(const Button& b) {
  // 版 20: 厚さのボタンは、どちらのページでも次のページへ進むだけ(送らない)。記録は差のページで送る(版 15〜19 は入れた厚さで送った)。
  bool sends = !(b.id == B_NO || b.id == B_UP || b.id == B_DOWN || b.id == B_TAB || b.id == B_THICK || b.id == B_MOVED ||
                 b.id == B_CLOSE || b.id == B_SPC_FLIP || b.id == B_SPC_REPICK_REMOVED || b.id == B_SPC_REPICK_INSERTED ||
                 b.id == B_WAVE_BAD || b.id == B_WAVE_SIDE ||   // 版 26: 選ぶ画面へ進む・側を選ぶだけ(送らない)
                 b.id == B_SKIP_GATES || b.id == B_SKIP_YES ||  // 2026-12-04: ①②を飛ばす(パネルだけ。送らない)
                 (b.id == B_BACK && !aligningScreen()) ||
                 // 版 22: 外す差のページの差・測っていないは、入れる厚さのページへ進むだけ(送らない)。
                 (screen == SPACER_DIFF && spacerDiffRemoved && (b.id == B_DIFF || b.id == B_NOT_MEASURED)));
  // 版 27: 数字の画面。数字は 5 桁まで、消す・全部消すは打ってあるときだけ(どれも送らない)。決定は打ってあるときだけ(送る)。
  if (b.id == B_KEY_DIGIT) return (int)serialDigits.length() < SERIAL_MAX_DIGITS;
  if (b.id == B_KEY_DEL || b.id == B_KEY_CLEAR) return serialDigits.length() > 0;
  if (b.id == B_SERIAL_NO) return true;
  if (b.id == B_SERIAL_DECIDE && serialDigits.length() == 0) return false;
  // 2026-12-03: 厚さのボタンは向きに合うものだけ(spacerThickSelectable)。外すより厚い・薄いものに絞る。
  if (b.id == B_THICK && !spacerThickSelectable(b.value)) return false;
  // 版 26: 手直し中は「波形がおかしい」を押せない(もう手直しを始めている。PC も断る)。
  if (b.id == B_WAVE_BAD && reworking) return false;
  if (!sends) return true;
  // 版 26: 使えない値は、側を選んでから。手直し中は押せない。
  if (b.id == B_WAVE_VALUE && (waveSide < 0 || reworking)) return false;
  // 取消の「はい」は、PC から今の取消の対象が届いていて、取り消せるものがあるときだけ(版 5)。
  if (b.id == B_YES && (!lastRecordKnown || lastRecordKind == 0 || lastRecordKind == 'X')) return false;
  // ノズルの画面では、合わせている側でない方の発振器は押し間違いなので押せない(版 6、人の決定)。
  if (b.id == B_PHASE && screen == NOZZLE && (b.value < PHASE_PER_SIDE) != (side == 'P')) return false;
  // 学習モードの「測定停止」は測っている間だけ(版 7)。通常モードはいつでも押せる(版 6 のまま)。
  if (b.id == B_STOP && panelMode == 'L' && !pcMeasuring) return false;
  // 判定(版 13)・最大流量の「確認した」(版 14)は、測っている間か、直前の記録が止めた測定のときだけ
  // (前の測定を、そのあとの操作のあとに読まないため。版 13 は測っている間だけだった)。
  if ((b.id == B_JUDGE || b.id == B_FLOW_DONE) && !measurementReadable()) return false;
  // 版 21: ②の「確認した」は PC・CR の両方が済んでから(PC も断る)。済みの側のボタンは押せない(済みの色で出す。drawButton)。
  if (b.id == B_FLOW_DONE && !(flowLiveDone(0) && flowLiveDone(1))) return false;
  if (flowLiveDoneSide(b) >= 0) return false;
  // 版 19: 手順外の手直しの途中は完了を押せない(PC も断る。「手直しを終えた」が先)。
  if ((b.id == B_DONE || b.id == B_FORCE_DONE) && reworking) return false;   // 版 23 の「それでも完了する」も
  return currentPath != PATH_NONE && pathAlive(currentPath) && pendingLine.length() == 0 && !pcBusy;
}

// ---- 描画 ---------------------------------------------------------------
void drawLabel(const char* label, int cx, int cy, uint16_t color) {
  M5.Display.setTextColor(color);
  M5.Display.setTextDatum(middle_center);
  const char* nl = strchr(label, '\n');
  if (!nl) {
    M5.Display.drawString(label, cx, cy);
    return;
  }
  String first = String(label).substring(0, nl - label);
  int lineH = M5.Display.fontHeight() + 8;
  M5.Display.drawString(first, cx, cy - lineH / 2);
  M5.Display.drawString(nl + 1, cx, cy + lineH / 2);
}

void drawButton(const Button& b) {
  bool enabled = buttonEnabled(b);
  bool pressed = (&b - buttons) == pressedIndex;   // b は buttons の要素
  uint16_t bg = !enabled ? C_DISABLED : pressed ? C_PRESSED : b.selected ? C_SELECTED : b.color;
  uint16_t fg = !enabled ? C_DISABLED_TEXT : (pressed || b.selected) ? TFT_BLACK : C_TEXT;
  // 版 21: ②の済みの側は押せないが、値が読めるよう灰色にせず、合うは緑・高い・低いは黄土色で出す(結果の画面と同じ色)。
  int doneSide = flowLiveDoneSide(b);
  if (doneSide >= 0) {
    bg = flowLiveLevels[doneSide] == 'M' ? C_MSG_OK : C_MSG_WARN;
    fg = C_TEXT;
  }
  // 2026-12-04: ①②の画面の右上の「③」の枠。流れの表示(drawGateSteps)と同じ形・文字で描き、押せることが分かるよう白い縁を付ける。
  if (b.id == B_SKIP_GATES) {
    M5.Display.fillRoundRect(b.x, b.y, b.w, b.h, 14, pressed ? C_PRESSED : C_UNSELECTED);
    M5.Display.drawRoundRect(b.x, b.y, b.w, b.h, 14, TFT_WHITE);
    M5.Display.drawRoundRect(b.x + 1, b.y + 1, b.w - 2, b.h - 2, 13, TFT_WHITE);
    M5.Display.setTextDatum(middle_center);
    M5.Display.setTextColor(pressed ? TFT_BLACK : C_SUBTEXT);
    drawFittedString(b.label, &fonts::lgfxJapanGothicP_32, 1.0f, b.x + b.w / 2, b.y + b.h / 2, b.w - 20);
    M5.Display.setTextDatum(middle_left);
    M5.Display.setTextColor(C_TEXT);
    return;
  }
  M5.Display.fillRoundRect(b.x, b.y, b.w, b.h, 18, bg);
  if (b.selected) M5.Display.drawRoundRect(b.x, b.y, b.w, b.h, 18, TFT_WHITE);
  M5.Display.setFont(&fonts::lgfxJapanGothicP_40);
  // 厚さのボタンは、下の帯をなくして高くなった分だけ数字も大きくする(2026-11-25)。
  float textSize = b.h >= 200 || (b.id == B_THICK && b.h >= 110) ? 1.25f : 1.0f;
  // 発振器のボタンは電流の文字(例 "+25.5mA↑")が長いので、ボタンの幅に収まるまで小さくする(版 7)。
  // 4 つとも同じ大きさにする(短い "0.0mA↑" だけ大きく見えたため。2026-11-27 人の指摘)。いちばん長い名前で決める。
  // 版 12: ちょんちょんの画面の DC のボタンも同じ決め方(DC の名前も含めて、いちばん長い名前で 8 つとも同じ大きさ)。
  if (b.id == B_PHASE && maxFlowGateShown()) {
    // 版 21: ②の 2 つの大きなボタンは、それぞれの名前(済みなら値)が幅と高さに収まる大きさにする(大きくて 1.25 倍)。
    M5.Display.setTextSize(1.0f);
    const char* nl = strchr(b.label, '\n');
    int w = nl ? max(M5.Display.textWidth(String(b.label).substring(0, nl - b.label)), M5.Display.textWidth(nl + 1))
               : M5.Display.textWidth(b.label);
    textSize = 1.25f;
    int room = b.w - 40;
    if (w > 0 && w * textSize > room) textSize = (float)room / w;
    int lines = M5.Display.fontHeight() * 2 + 8;
    int roomH = b.h - 80;
    if (lines > 0 && lines * textSize > roomH) textSize = (float)roomH / lines;
  } else if (b.id == B_PHASE || b.id == B_DC) {
    M5.Display.setTextSize(1.0f);
    int widest = 0;
    int labelCount = screen == TAP ? PHASE_COUNT + 2 : PHASE_COUNT;   // 版 12: ちょんちょんの画面は DC もある(版 21 で②は上で別に決める)
    for (int i = 0; i < labelCount; ++i) {
      const char* label = i < PHASE_COUNT ? phaseLabels[i] : DC_LABELS[i - PHASE_COUNT];
      const char* nl = strchr(label, '\n');
      int w = nl ? max(M5.Display.textWidth(String(label).substring(0, nl - label)), M5.Display.textWidth(nl + 1))
                 : M5.Display.textWidth(label);
      widest = max(widest, w);
    }
    int room = b.w - 24;
    if (widest > 0 && widest * textSize > room) textSize = (float)room / widest;
    // 版 8: 2 段にして低くなったので、2 行と「測定中」が入る高さにも収める(6 つとも同じ大きさ)。
    int lines = M5.Display.fontHeight() * 2 + 8;
    int roomH = b.h - 56;
    if (lines > 0 && lines * textSize > roomH) textSize = (float)roomH / lines;
  } else if (b.id == B_KEY_DIGIT) {
    // 版 27: 数字は大きく(ボタンの高さに収まる大きさ。2 倍まで)。
    M5.Display.setTextSize(1.0f);
    int fh = M5.Display.fontHeight();
    textSize = fh > 0 ? min(2.0f, (float)(b.h - 24) / fh) : 1.0f;
  } else {
    // ほかのボタンも、いちばん長い行がボタンの幅に収まらなければ小さくする(2026-12-03、人の写真: スペーサーの警告の画面で
    // 「「上げる」に直す」「外した厚さから」がはみ出した)。収まっているボタンの大きさは変わらない。
    M5.Display.setTextSize(1.0f);
    const char* nl = strchr(b.label, '\n');
    int widest = nl ? max(M5.Display.textWidth(String(b.label).substring(0, nl - b.label)), M5.Display.textWidth(nl + 1))
                    : M5.Display.textWidth(b.label);
    int room = b.w - 24;
    if (widest > 0 && widest * textSize > room) textSize = (float)room / widest;
  }
  M5.Display.setTextSize(textSize);
  bool measuring = (b.id == B_PHASE && b.value == measuringPhase) || (b.id == B_DC && b.value == measuringDc);
  drawLabel(b.label, b.x + b.w / 2, b.y + b.h / 2 - (measuring ? 18 : 0), fg);
  M5.Display.setTextSize(1.0f);
  if (measuring) {
    // 測っている位相(版 6): 黄色の太い枠と「測定中」。
    for (int i = 0; i < 6; ++i) M5.Display.drawRoundRect(b.x + i, b.y + i, b.w - i * 2, b.h - i * 2, 18 - i, C_SELECTED);
    M5.Display.setFont(&fonts::lgfxJapanGothicP_32);
    M5.Display.setTextColor(C_SELECTED);
    M5.Display.setTextDatum(bottom_center);
    M5.Display.drawString("測定中", b.x + b.w / 2, b.y + b.h - 14);
  }
}

void drawHeader() {
  const int W = M5.Display.width();
  M5.Display.fillRect(0, 0, W, HEADER_H, C_HEADER);
  M5.Display.setFont(&fonts::lgfxJapanGothicP_32);
  M5.Display.setTextSize(1.0f);
  M5.Display.setTextColor(C_TEXT);
  M5.Display.setTextDatum(middle_left);
  M5.Display.drawString("調整記録パネル", GAP, HEADER_H / 2);

  // 電池残量(と Wi-Fi を始められなかったとき)。題名の右。
  String power = batteryLevel < 0 ? String("電池なし")
               : String(batteryCharging ? "充電中 " : "電池 ") + batteryLevel + "%";
  if (!wifiStarted) power += "　Wi-Fi なし";
  M5.Display.setTextColor(batteryLevel >= 0 && batteryLevel <= LOW_BATTERY_LEVEL && !batteryCharging ? C_MSG_WARN_TEXT : C_SUBTEXT);
  // 版 18: 一時停止のボタンの左に収める(「Wi-Fi なし」が付いて長いときは縮める)。
  drawFittedString(power, &fonts::lgfxJapanGothicP_32, 1.0f, POWER_X, HEADER_H / 2, PAUSE_X - GAP - POWER_X);
  M5.Display.setTextColor(C_TEXT);

  uint16_t dot;
  String state;
  if (currentPath == PATH_NONE) {
    bool any = usbConnected || wifiClientAlive();
    dot = any ? C_MSG_WARN : C_MSG_ERROR;
    state = any ? "PC：アプリの確認を待っています" : "PC：つながっていません";
  }
  else if (pendingLine.length()) { dot = C_MSG_WARN; state = String("PC：返事を待っています（") + pathName(currentPath) + "）"; }
  else { dot = C_MSG_OK; state = String("PC：") + pathName(currentPath) + " でつながっています"; }
  M5.Display.setTextDatum(middle_right);
  M5.Display.drawString(state, W - GAP, HEADER_H / 2);
  int textW = M5.Display.textWidth(state.c_str());
  M5.Display.fillCircle(W - GAP - textW - 26, HEADER_H / 2, 14, dot);
}

void drawFooter() {
  const int W = M5.Display.width();
  const int H = M5.Display.height();
  if (adviceShown()) {
    // 版 25: 次の操作の指示。1 行目が指示(大きく)、2 行目が過去の例か読めている値。
    M5.Display.fillRect(0, H - FOOTER_H, W, FOOTER_H, C_ADVICE);
    M5.Display.setTextColor(C_TEXT);
    M5.Display.setTextDatum(middle_left);
    const int maxW = W - GAP * 2;
    if (adviceDetail.length() == 0) {
      drawFittedString(adviceTitle, &fonts::lgfxJapanGothicP_40, 1.0f, GAP, H - FOOTER_H / 2, maxW);
      return;
    }
    drawFittedString(adviceTitle, &fonts::lgfxJapanGothicP_40, 1.0f, GAP, H - FOOTER_H + 32, maxW);
    M5.Display.setTextColor(C_ADVICE_TEXT);
    drawFittedString(adviceDetail, &fonts::lgfxJapanGothicP_28, 1.0f, GAP, H - FOOTER_H + 82, maxW);
    M5.Display.setTextColor(C_TEXT);
    return;
  }
  uint16_t bg = messageKind == MSG_OK ? C_MSG_OK : messageKind == MSG_WARN ? C_MSG_WARN
              : messageKind == MSG_ERROR ? C_MSG_ERROR : C_MSG_INFO;
  M5.Display.fillRect(0, H - FOOTER_H, W, FOOTER_H, bg);
  M5.Display.setTextColor(C_TEXT);
  M5.Display.setTextDatum(middle_left);
  if (messageTitle.length() == 0) return;   // ふだん(つながっていて知らせがない)は文字を出さない
  // 2026-11-25(人の指示): 文字を大きくした。前は 1 行のとき 40、2 行のとき 36 と 28。
  // 帯の幅に入らない長い知らせは、入る大きさまで小さくする。
  const int maxW = W - GAP * 2;
  if (messageDetail.length() == 0) {
    drawFittedString(messageTitle, &fonts::lgfxJapanGothicP_40, 1.25f, GAP, H - FOOTER_H / 2, maxW);
    return;
  }
  drawFittedString(messageTitle, &fonts::lgfxJapanGothicP_40, 1.0f, GAP, H - FOOTER_H + 32, maxW);
  drawFittedString(messageDetail, &fonts::lgfxJapanGothicP_32, 1.0f, GAP, H - FOOTER_H + 82, maxW);
}

// 左寄せで 1 行書く。maxW に入らなければ入る大きさまで縮める(読めなくならないよう 0.6 倍までに留める)。
void drawFittedString(const String& text, const lgfx::IFont* font, float scale, int x, int y, int maxW) {
  M5.Display.setFont(font);
  M5.Display.setTextSize(1.0f);
  int width = M5.Display.textWidth(text.c_str());
  if (width > 0 && width * scale > maxW) scale = (float)maxW / width;
  if (scale < 0.6f) scale = 0.6f;
  M5.Display.setTextSize(scale);
  M5.Display.drawString(text, x, y);
  M5.Display.setTextSize(1.0f);
}

// シリアル番号が入っていない間の画面(2026-12-01)。上の帯の下を全部使い、大きく出す。
// 版 27: 下の行は、触れると数字の画面になることを言う(版 26 までは PC が LAST:X: で送る理由の「（…）」の中、PC で入れる案内)。
void drawSerialMissing() {
  const int W = M5.Display.width();
  const int H = M5.Display.height();
  M5.Display.fillRect(0, HEADER_H, W, H - HEADER_H, C_MSG_WARN);
  const int maxW = W - GAP * 4;
  const int midY = HEADER_H + (H - HEADER_H) / 2;
  M5.Display.setTextColor(C_TEXT);
  M5.Display.setTextDatum(middle_center);
  drawFittedString("シリアル番号を入れてください", &fonts::lgfxJapanGothicP_40, 2.2f, W / 2, midY - 90, maxW);
  drawFittedString("画面に触れると、ここで番号を打てます", &fonts::lgfxJapanGothicP_40, 1.0f, W / 2, midY + 60, maxW);
  drawFittedString("（PC の画面の「シリアル番号」でも入れられます）", &fonts::lgfxJapanGothicP_32, 1.0f, W / 2, midY + 130, maxW);
  M5.Display.setTextDatum(middle_left);
}

// 版 27: 数字の画面。右の列の上に打った数字を大きく出す(ボタンは layoutButtons)。
void drawSerialKeypad() {
  const int W = M5.Display.width();
  const int rightW = 300;
  const int rightX = W - GAP - rightW;
  const int top = HEADER_H + GAP;
  M5.Display.fillRoundRect(rightX, top, rightW, SERIAL_DISPLAY_H, 18, C_HEADER);
  M5.Display.drawRoundRect(rightX, top, rightW, SERIAL_DISPLAY_H, 18, C_SUBTEXT);
  M5.Display.setTextDatum(middle_center);
  M5.Display.setTextColor(C_SUBTEXT);
  drawFittedString("シリアル番号", &fonts::lgfxJapanGothicP_28, 1.0f, rightX + rightW / 2, top + 30, rightW - 20);
  M5.Display.setTextColor(serialDigits.length() ? C_TEXT : C_DISABLED_TEXT);
  drawFittedString(serialDigits.length() ? String("SN ") + serialDigits : String("SN ―"), &fonts::lgfxJapanGothicP_40, 1.8f,
                   rightX + rightW / 2, top + 95, rightW - 24);
  M5.Display.setTextColor(C_TEXT);
  M5.Display.setTextDatum(middle_left);
}

// 版 27: 前に記録がある番号の確かめの画面。文は PC の確認の窓と同じ(SERIALASK: の文)。
void drawSerialAsk() {
  const int W = M5.Display.width();
  const int maxW = W - GAP * 2;
  int y = HEADER_H + GAP + 40;
  M5.Display.setTextDatum(middle_left);
  M5.Display.setTextColor(C_TEXT);
  drawFittedString(serialAskNumber + " は前に記録があります", &fonts::lgfxJapanGothicP_40, 1.25f, GAP, y, maxW);
  M5.Display.setTextColor(C_SUBTEXT);
  drawFittedString(serialAskText, &fonts::lgfxJapanGothicP_32, 1.0f, GAP, y + 75, maxW);
  M5.Display.setTextColor(C_TEXT);
  drawFittedString("続きとして記録しますか？", &fonts::lgfxJapanGothicP_40, 1.0f, GAP, y + 145, maxW);
}

void drawTitle(const String& text) {
  M5.Display.setFont(&fonts::lgfxJapanGothicP_36);
  M5.Display.setTextSize(1.0f);
  M5.Display.setTextColor(C_TEXT);
  M5.Display.setTextDatum(middle_left);
  // 右の列(戻る)の下に隠れないよう、左の領域の幅に入らなければ縮める(版 5 で印の文字が付いて長くなるため)。
  const int leftW = M5.Display.width() - GAP - 300 - GAP - GAP;
  drawFittedString(text, &fonts::lgfxJapanGothicP_36, 1.0f, GAP, HEADER_H + GAP + 30, leftW);
}

// ①ノズルの確認・②最大流量の確認の題名(2026-12-01 人の指摘「なぜこの画面に来たか分からない」)。
// 1 行目はなぜここにいるか、2 行目は何のためか(小さめ・灰色)。
// 手順外の手直しの途中の帯(版 19)。1 画面目のボタンの上に、茶色の帯で「手直し中（手順外）」と終え方を出す。
void drawReworkBand() {
  const int W = M5.Display.width();
  const int y = HEADER_H + GAP;
  const int h = REWORK_BAND_H - GAP;
  M5.Display.fillRoundRect(GAP, y, W - GAP * 2, h, 12, C_REWORK);
  M5.Display.setTextColor(C_TEXT);
  M5.Display.setTextDatum(middle_left);
  M5.Display.setFont(&fonts::lgfxJapanGothicP_32);
  M5.Display.setTextSize(1.0f);
  M5.Display.drawString("手直し中（手順外）", GAP * 2, y + h / 2);
  M5.Display.setTextDatum(middle_right);
  M5.Display.setFont(&fonts::lgfxJapanGothicP_28);
  M5.Display.drawString("中身は記録しません。終えたら「手直しを終えた」", W - GAP * 2, y + h / 2);
}

void drawGateTitle(const String& first, const String& second) {
  const int leftW = M5.Display.width() - GAP - 300 - GAP - GAP;
  M5.Display.setTextDatum(middle_left);
  M5.Display.setTextColor(C_TEXT);
  drawFittedString(first, &fonts::lgfxJapanGothicP_36, 1.0f, GAP, HEADER_H + GAP + 26, leftW);
  M5.Display.setTextColor(C_SUBTEXT);
  drawFittedString(second, &fonts::lgfxJapanGothicP_28, 1.0f, GAP, HEADER_H + GAP + 70, leftW);
  M5.Display.setTextColor(C_TEXT);
}

// 右の列の上に、番号ごとの流れ(① ノズルの確認 → ② 最大流量の確認 → ③ 操作を選ぶ)と今いる所を出す(2026-12-01)。
// current: 今いる段(1 か 2)。済んだ段は緑で「済」、今の段は黄色、まだの段は暗い色。
// 2026-12-04: ③は押せる枠(B_SKIP_GATES。①②を飛ばす)にしたので、ここでは①②だけ描く(③は drawButton が描く)。
void drawGateSteps(int current) {
  const int W = M5.Display.width();
  const int x = W - GAP - 300;
  const int top = HEADER_H + GAP;
  const int h = GATE_STEP_H;
  const char* labels[2] = {"① ノズルの確認", "② 最大流量の確認"};
  for (int i = 0; i < 2; ++i) {
    int step = i + 1;
    int y = top + (h + GATE_STEP_GAP) * i;
    bool done = step < current, now = step == current;
    uint16_t bg = done ? C_DONE : now ? C_SELECTED : C_UNSELECTED;
    M5.Display.fillRoundRect(x, y, 300, h, 14, bg);
    M5.Display.setTextDatum(middle_center);
    M5.Display.setTextColor(now ? TFT_BLACK : done ? C_TEXT : C_SUBTEXT);
    String label = String(labels[i]) + (done ? " 済" : "");
    drawFittedString(label, &fonts::lgfxJapanGothicP_32, 1.0f, x + 150, y + h / 2, 280);
  }
  M5.Display.setTextDatum(middle_left);
  M5.Display.setTextColor(C_TEXT);
}

// 判定の結果の画面(版 13)。左に PC・CR × 立ち上がり・定格流量の表。合格は緑、不合格は赤、判定しないものは灰色で「―」と理由。
void drawResult() {
  const int W = M5.Display.width();
  const int H = M5.Display.height();
  const int leftW = W - GAP - 300 - GAP - GAP;
  drawTitle("判定の結果（目安。正式な判定は結果の Excel）");
  const int labelW = 110;
  const int headerY = HEADER_H + GAP + 70;
  const int headerH = 50;
  const int rangeH = 80;
  const int tableTop = headerY + headerH;
  const int tableBottom = H - FOOTER_H - GAP - rangeH;
  const int cellW = (leftW - labelW - GAP * 2) / 2;
  const int cellH = (tableBottom - tableTop - GAP) / 2;
  M5.Display.setTextColor(C_SUBTEXT);
  M5.Display.setTextDatum(middle_center);
  M5.Display.setFont(&fonts::lgfxJapanGothicP_32);
  M5.Display.setTextSize(1.0f);
  const char* heads[2] = {"立ち上がり", "定格流量（±30mA）"};
  for (int c = 0; c < 2; ++c)
    M5.Display.drawString(heads[c], GAP + labelW + GAP + (cellW + GAP) * c + cellW / 2, headerY + headerH / 2);
  const char* rows[2] = {"PC", "CR"};
  for (int r = 0; r < 2; ++r) {
    int y = tableTop + (cellH + GAP) * r;
    M5.Display.setFont(&fonts::lgfxJapanGothicP_40);
    M5.Display.setTextSize(1.25f);
    M5.Display.setTextColor(C_TEXT);
    M5.Display.setTextDatum(middle_center);
    M5.Display.drawString(rows[r], GAP + labelW / 2, y + cellH / 2);
    for (int c = 0; c < 2; ++c) {
      int i = r * 2 + c;
      int x = GAP + labelW + GAP + (cellW + GAP) * c;
      char mark = judgeMarks[i];
      uint16_t bg = mark == 'O' ? C_MSG_OK : mark == 'X' ? C_MSG_ERROR : C_DISABLED;
      M5.Display.fillRoundRect(x, y, cellW, cellH, 18, bg);
      M5.Display.setTextDatum(middle_center);
      M5.Display.setTextColor(mark == 'N' ? C_DISABLED_TEXT : C_TEXT);
      if (mark == 'N') {
        drawFittedString("―", &fonts::lgfxJapanGothicP_40, 1.5f, x + cellW / 2, y + cellH / 2 - 30, cellW - 24);
        drawFittedString(judgeTexts[i], &fonts::lgfxJapanGothicP_28, 1.0f, x + cellW / 2, y + cellH / 2 + 40, cellW - 24);
      } else {
        drawFittedString(mark == 'O' ? "〇 合格" : "× 不合格", &fonts::lgfxJapanGothicP_40, 1.25f, x + cellW / 2, y + cellH / 2 - 34, cellW - 24);
        drawFittedString(judgeTexts[i], &fonts::lgfxJapanGothicP_40, 1.0f, x + cellW / 2, y + cellH / 2 + 38, cellW - 24);
      }
    }
  }
  // 合格範囲(PC が送る。結果の Excel の雛形の値)。
  M5.Display.setTextColor(C_SUBTEXT);
  M5.Display.setTextDatum(middle_left);
  drawFittedString(judgeRanges[0], &fonts::lgfxJapanGothicP_28, 1.0f, GAP, tableBottom + 22, leftW);
  drawFittedString(judgeRanges[1], &fonts::lgfxJapanGothicP_28, 1.0f, GAP, tableBottom + 60, leftW);
  M5.Display.setTextColor(C_TEXT);
}

// 最大流量の確認の結果の画面(版 14)。PC・CR の 2 段。合うは緑、高い・低いは黄土色、読めなかったものは灰色で「―」と理由。
// 次の操作の提案は出さない(人の決定「まだまだ先の話」)。
void drawFlowResult() {
  const int W = M5.Display.width();
  const int H = M5.Display.height();
  const int leftW = W - GAP - 300 - GAP - GAP;
  drawTitle("最大流量の確認（±30mA の流量）");
  const int labelW = 110;
  const int rangeH = 60;
  const int tableTop = HEADER_H + GAP + 70;
  const int tableBottom = H - FOOTER_H - GAP - rangeH;
  const int cellW = leftW - labelW - GAP;
  const int cellH = (tableBottom - tableTop - GAP) / 2;
  const char* rows[2] = {"PC", "CR"};
  for (int r = 0; r < 2; ++r) {
    int y = tableTop + (cellH + GAP) * r;
    M5.Display.setFont(&fonts::lgfxJapanGothicP_40);
    M5.Display.setTextSize(1.25f);
    M5.Display.setTextColor(C_TEXT);
    M5.Display.setTextDatum(middle_center);
    M5.Display.drawString(rows[r], GAP + labelW / 2, y + cellH / 2);
    int x = GAP + labelW + GAP;
    char level = flowLevels[r];
    uint16_t bg = level == 'M' ? C_MSG_OK : level == 'N' ? C_DISABLED : C_MSG_WARN;
    M5.Display.fillRoundRect(x, y, cellW, cellH, 18, bg);
    M5.Display.setTextDatum(middle_center);
    M5.Display.setTextColor(level == 'N' ? C_DISABLED_TEXT : C_TEXT);
    const char* levelText = level == 'H' ? "高い" : level == 'M' ? "合う" : level == 'L' ? "低い" : "―";
    drawFittedString(levelText, &fonts::lgfxJapanGothicP_40, 1.5f, x + cellW / 2, y + cellH / 2 - 36, cellW - 24);
    drawFittedString(flowTexts[r], &fonts::lgfxJapanGothicP_40, 1.0f, x + cellW / 2, y + cellH / 2 + 40, cellW - 24);
  }
  // 合う範囲(暫定。PC が送る)。
  M5.Display.setTextColor(C_SUBTEXT);
  M5.Display.setTextDatum(middle_left);
  drawFittedString(flowRange, &fonts::lgfxJapanGothicP_28, 1.0f, GAP, tableBottom + 30, leftW);
  M5.Display.setTextColor(C_TEXT);
}

void drawScreen() {
  layoutButtons();
  M5.Display.startWrite();
  M5.Display.fillScreen(C_BG);
  drawHeader();

  if (serialMissingShown()) {
    // 版 27: 案内(画面いっぱい)・数字の画面・確かめの画面。
    if (serialEntry == SE_KEYPAD) drawSerialKeypad();
    else if (serialEntry == SE_ASK) drawSerialAsk();
    else drawSerialMissing();
    for (int i = 0; i < buttonCount; ++i) drawButton(buttons[i]);
    if (footerShown()) drawFooter();
    M5.Display.endWrite();
    dirty = false;
    return;
  }

  // 版 19: 手順外の手直しの途中の 1 画面目は、上に帯を出す(ボタンは layoutButtons がその下に並べる)。
  if (reworkHomeShown()) drawReworkBand();

  // 「測定中に動かした」の印が入っていれば、操作を選ぶページの題名に出す(版 5)。
  String moved = movedMark ? "（測定中に動かした）" : "";
  // 版 7: 印が入っているときは、何を選ぶのかを題名で言う。
  // 2026-12-01(人の指摘「なぜこの画面に来たか分からない」): ①②は題名を 2 行にし、右の列の上に流れを出す。
  if (nozzleGateShown() && nozzleChecksDone()) {   // 2026-12-03: 両方済んで、位置再確認か②かを選ぶ
    drawGateTitle("ノズルの確認が済みました。位置再確認か、最大流量の確認へ進むかを選んでください",
                  "確かめ直す側を押すとノズルの画面へ。よければ「最大流量の確認へ進む」");
    drawGateSteps(1);
  } else if (nozzleGateShown()) {
    drawGateTitle("最初に、ノズルの位置を P 側・R 側とも確かめてください",
                  "番号を決めたときと、着磁・減磁・スペーサーのあとは、ここから始めます");
    drawGateSteps(1);
  } else if (maxFlowGateShown()) {   // 版 14
    // 版 21: 2 行目は押し方(位相2 で測ると値が出て済みになる)。
    drawGateTitle("ノズルの確認が済みました。次は最大流量を見ます",
                  "PC・CR の位相2 で測ると、±30mA を通ったところで値が出て「済み」になります");
    drawGateSteps(2);
  }
  else if (screen == FLOW_RESULT) drawFlowResult();   // 版 14
  else if (screen == OPS) drawTitle(movedMark ? String("測定中にしてしまった操作を選んでください") : String("再調整：操作を選んでください"));
  else if (screen == DEMAG) drawTitle("減磁：程度を選んでください" + moved);   // 版 11: ちょんちょんは合わせる画面へ進む
  else if (screen == SPACER) drawTitle(String("スペーサー ") + side + " 側：向きを選んでください" + moved);
  else if (screen == NOZZLE) drawTitle(String(side) + " 側の立ち上がりを合わせています");
  else if (screen == TAP) drawTitle("ちょんちょんで減磁しています（波形を見ながら）");   // 版 11
  else if (screen == RESULT) drawResult();   // 版 13
  else if (screen == WAVE_BAD) drawWaveBad();   // 版 26
  else if (screen == SPACER_PICK) drawSpacerPickLabel();   // 題名は出さない(2026-11-19、人の決定)。版 15: 札だけ
  else if (screen == SPACER_DIFF) {
    // 版 20: 版 3〜14 と同じ出し方。題名に向きと「外した→入れた」の厚さ。
    // 版 22: 外す差のページは、題名に外す厚さだけを出し、下の案内を外す方の色にする(入れる差のページと見分けるため)。
    if (spacerDiffRemoved) {
      drawTitle(String("スペーサー ") + side + " 側・" + (spacerUp ? "上げる" : "下げる") + "・外す " +
                (removedIndex >= 0 ? SPACER_THICKNESSES[removedIndex] : "?") + moved);
    } else {
      drawTitle(String("スペーサー ") + side + " 側・" + (spacerUp ? "上げる" : "下げる") + "・" +
                (removedIndex >= 0 ? SPACER_THICKNESSES[removedIndex] : "?") + "→" +
                (spacerIndex >= 0 ? SPACER_THICKNESSES[spacerIndex] : "?") + moved);
    }
    M5.Display.setFont(&fonts::lgfxJapanGothicP_32);
    M5.Display.setTextColor(spacerDiffRemoved ? C_MSG_WARN_TEXT : C_SUBTEXT);
    M5.Display.setTextDatum(middle_left);
    M5.Display.drawString(spacerDiffRemoved ? "外すスペーサーの表示との差（μm）を選ぶ。次に、入れる厚さを選びます"
                                            : "入れる厚さの表示との差（μm）を押すと記録します",
                          GAP, HEADER_H + GAP + 30 + 60);
  } else if (screen == SPACER_WARN) {
    drawSpacerWarning();
  } else if (screen == DONE_CONFIRM) {
    drawDoneConfirm();
  } else if (screen == SKIP_CONFIRM) {
    drawSkipConfirm();   // 2026-12-04
  } else if (screen == UNDO_CONFIRM) {
    drawTitle("取消");
    M5.Display.setFont(&fonts::lgfxJapanGothicP_40);
    M5.Display.setTextColor(C_TEXT);
    M5.Display.setTextDatum(middle_left);
    int y = HEADER_H + GAP + 110;
    // 何が消えるかは PC が LAST: で知らせる(版 5)。届くまでは「はい」を押せない。
    if (!lastRecordKnown) {
      M5.Display.drawString("PC に直前の記録を問い合わせています…", GAP, y);
    } else if (lastRecordKind == 'M') {
      M5.Display.drawString("直前の測定を使わないにしますか", GAP, y);
      M5.Display.drawString("「" + lastRecordText + "」", GAP, y + 70);
      M5.Display.setFont(&fonts::lgfxJapanGothicP_28);
      M5.Display.setTextColor(C_SUBTEXT);
      M5.Display.drawString("（波形のファイルは残り、台帳に「使わない」と書きます）", GAP, y + 130);
    } else if (lastRecordKind == 'O') {
      M5.Display.drawString("直前の操作を取り消しますか", GAP, y);
      M5.Display.drawString("「" + lastRecordText + "」", GAP, y + 70);
    } else if (lastRecordKind == 'X') {
      // 確認を開いたあとに番号が空になった(完了など)。押したときと同じ理由を出す。
      int open = lastRecordText.indexOf("（");
      M5.Display.drawString(open > 0 ? lastRecordText.substring(0, open) : lastRecordText, GAP, y);
      if (open > 0) {
        M5.Display.setFont(&fonts::lgfxJapanGothicP_28);
        M5.Display.setTextColor(C_SUBTEXT);
        M5.Display.drawString(lastRecordText.substring(open), GAP, y + 70);
      }
    } else {
      M5.Display.drawString("取り消せる記録がありません", GAP, y);
      M5.Display.setFont(&fonts::lgfxJapanGothicP_28);
      M5.Display.setTextColor(C_SUBTEXT);
      M5.Display.drawString("（完了・シリアル番号のあとと、取り消したあとは取り消せません）", GAP, y + 70);
    }
  }

  for (int i = 0; i < buttonCount; ++i) drawButton(buttons[i]);
  if (footerShown()) drawFooter();
  M5.Display.endWrite();
  dirty = false;
}

void redrawButton(int index) {
  if (index < 0 || index >= buttonCount) return;
  M5.Display.startWrite();
  drawButton(buttons[index]);
  M5.Display.endWrite();
}

// ---- タッチ -------------------------------------------------------------
// 指の下のボタンの番号(buttons の添字)。押せないボタン・ボタンの外は -1。
int hitTest(int x, int y) {
  for (int i = 0; i < buttonCount; ++i) {
    const Button& b = buttons[i];
    if (x >= b.x && x < b.x + b.w && y >= b.y && y < b.y + b.h) return buttonEnabled(b) ? i : -1;
  }
  return -1;
}

// 入れた厚さと外した厚さの比べ(2026-12-03)。入れた方が厚ければ 1、薄ければ -1、同じなら 0(どちらか未選択も 0)。
// 箱の表示は小数 3 桁なので、0.0005 mm より小さい違いは同じとみなす。
int spacerThicknessCompare() {
  if (spacerIndex < 0 || removedIndex < 0) return 0;
  float d = atof(SPACER_THICKNESSES[spacerIndex]) - atof(SPACER_THICKNESSES[removedIndex]);
  return d > 0.0005f ? 1 : d < -0.0005f ? -1 : 0;
}

// 向きと厚さが合っているか(2026-12-03、人の指摘)。上げる = 入れた方が厚い、下げる = 入れた方が薄い(P 側・R 側とも)。
bool spacerDirectionMatches() {
  int c = spacerThicknessCompare();
  return spacerUp ? c > 0 : c < 0;
}

// 厚さのボタンを押せるか(2026-12-03、人の指示「上げるで外す 0.45 を選んだら、入れるは 0.45 以上しか押せないように。下げるも同じ」)。
// 入れる厚さのページ: 上げるなら外す厚さより厚いものだけ、下げるなら薄いものだけ(同じ厚さは向きと合わないので押せない。警告の決まりと同じ)。
// 外す厚さのページ: 上げるならいちばん厚いもの、下げるならいちばん薄いものは、入れられるものが無いので押せない。
bool spacerThickSelectable(int index) {
  if (index < 0 || index >= SPACER_COUNT) return false;
  float t = atof(SPACER_THICKNESSES[index]);
  if (spacerPickRemoved) {
    for (int i = 0; i < SPACER_COUNT; ++i) {
      float d = atof(SPACER_THICKNESSES[i]) - t;
      if (spacerUp ? d > 0.0005f : d < -0.0005f) return true;
    }
    return false;
  }
  if (removedIndex < 0) return true;
  float d = t - atof(SPACER_THICKNESSES[removedIndex]);
  return spacerUp ? d > 0.0005f : d < -0.0005f;
}

// 向きと厚さが合わないときの警告の画面(2026-12-03)。赤い帯に何が合わないかを大きく出し、その下に決まりを出す。
// 波形がおかしいの選ぶ画面(版 26)。題名と、上の段(側)・下の段(使えない値)の見出し。ボタンは layoutButtons が並べる。
void drawWaveBad() {
  drawTitle("波形がおかしい：側と使えない値を選んでください");
  const int leftW = M5.Display.width() - GAP - 300 - GAP - GAP;
  const int contentTop = HEADER_H + GAP + 70;
  M5.Display.setTextDatum(middle_left);
  M5.Display.setTextColor(C_SUBTEXT);
  drawFittedString("1. おかしい側", &fonts::lgfxJapanGothicP_32, 1.0f, GAP, contentTop + 25, leftW);
  drawFittedString(waveSide < 0 ? "2. 学習に使えない値（先に側を選んでください）"
                                : "2. 学習に使えない値（押すと記録して、手順外の手直しを始めます）",
                   &fonts::lgfxJapanGothicP_32, 1.0f, GAP, contentTop + 50 + 130 + GAP + 30, leftW);
  M5.Display.setTextColor(C_TEXT);
}

// 完了の確認の画面(版 23)。そろっていない項目を 1 行ずつ出す(PC の JUDGEOK: の文を「、」で分ける)。
void drawDoneConfirm() {
  drawTitle("完了");
  const int leftW = M5.Display.width() - GAP - 300 - GAP - GAP;
  int y = HEADER_H + GAP + 110;
  M5.Display.setTextDatum(middle_left);
  if (judgeOk) {
    M5.Display.setTextColor(C_TEXT);
    drawFittedString("判定はそろっています", &fonts::lgfxJapanGothicP_40, 1.0f, GAP, y, leftW);
    return;
  }
  M5.Display.setTextColor(C_MSG_WARN_TEXT);
  drawFittedString("判定が合格になっていません", &fonts::lgfxJapanGothicP_40, 1.0f, GAP, y, leftW);
  M5.Display.setTextColor(C_TEXT);
  String rest = judgeMissing;
  int lineY = y + 55;
  for (int i = 0; i < 4 && rest.length() > 0; ++i) {
    int sep = rest.indexOf("、");
    String item = sep < 0 ? rest : rest.substring(0, sep);
    rest = sep < 0 ? String() : rest.substring(sep + strlen("、"));
    drawFittedString("・" + item, &fonts::lgfxJapanGothicP_32, 1.0f, GAP + 20, lineY, leftW - 20);
    lineY += 44;
  }
  M5.Display.setTextColor(C_SUBTEXT);
  drawFittedString("「それでも完了する」と、台帳の完了の行に「判定が未合格のまま完了」と残ります",
                   &fonts::lgfxJapanGothicP_28, 1.0f, GAP, lineY + 10, leftW);
}

// ①②を飛ばすかの確かめの画面(2026-12-04、人の要望と選択)。①が済んでいれば②だけを飛ばすと言う。
void drawSkipConfirm() {
  drawTitle("①②を飛ばす");
  const int leftW = M5.Display.width() - GAP - 300 - GAP - GAP;
  // 下の「はい」「いいえ」(高さ 220。上端は y = 370)に重ならないよう、文は 200〜350 に収める(画面の高さ 720)。
  int y = HEADER_H + GAP + 100;
  M5.Display.setTextDatum(middle_left);
  M5.Display.setTextColor(C_TEXT);
  drawFittedString(nozzleChecksDone() ? "②最大流量の確認を飛ばして、" : "①ノズルの確認と②最大流量の確認を飛ばして、",
                   &fonts::lgfxJapanGothicP_40, 1.0f, GAP, y, leftW);
  drawFittedString("1 画面目（③）へ進みますか", &fonts::lgfxJapanGothicP_40, 1.0f, GAP, y + 50, leftW);
  M5.Display.setTextColor(C_SUBTEXT);
  drawFittedString("台帳には残りません。着磁・減磁・スペーサーを記録すると、", &fonts::lgfxJapanGothicP_28, 1.0f, GAP, y + 100, leftW);
  drawFittedString("今までどおりノズルの確認（①）からに戻ります", &fonts::lgfxJapanGothicP_28, 1.0f, GAP, y + 135, leftW);
  M5.Display.setTextColor(C_TEXT);
}

void drawSpacerWarning() {
  if (spacerIndex < 0 || removedIndex < 0) return;
  const int leftW = M5.Display.width() - GAP - 300 - GAP - GAP;
  const int top = HEADER_H + GAP;
  const int bandH = 150;
  M5.Display.fillRoundRect(GAP, top, leftW, bandH, 18, C_MSG_ERROR);
  M5.Display.setTextColor(C_TEXT);
  M5.Display.setTextDatum(middle_left);
  drawFittedString(String("スペーサー ") + side + " 側：向きと厚さが合いません", &fonts::lgfxJapanGothicP_40, 1.0f,
                   GAP + 24, top + 45, leftW - 48);
  int c = spacerThicknessCompare();
  String change = String(SPACER_THICKNESSES[removedIndex]) + " → " + SPACER_THICKNESSES[spacerIndex] +
                  (c > 0 ? "（厚くなる）" : c < 0 ? "（薄くなる）" : "（同じ厚さ）");
  drawFittedString(String(spacerUp ? "「上げる」" : "「下げる」") + "なのに " + change, &fonts::lgfxJapanGothicP_40, 1.0f,
                   GAP + 24, top + 108, leftW - 48);
  M5.Display.setTextColor(C_SUBTEXT);
  drawFittedString("上げる ＝ 厚いスペーサーを入れる　／　下げる ＝ 薄いスペーサーを入れる", &fonts::lgfxJapanGothicP_32, 1.0f,
                   GAP, top + bandH + 45, leftW);
  drawFittedString("このままでは記録しません。実際にしたことに合わせて直してください", &fonts::lgfxJapanGothicP_32, 1.0f,
                   GAP, top + bandH + 95, leftW);
  M5.Display.setTextColor(C_TEXT);
}

// 版 20: ACT:SPACER:<側>:<向き>:<入れた厚さ>:<外した厚さ>:<差>。差を選んだ時点で送る(版 15〜19 は差なしで、入れた厚さで送った)。
// 版 22: 後ろに外した差(外す差のページで選んだもの)。入れる差を選んだ時点で送る。
void sendSpacer(const char* diff) {
  if (spacerIndex < 0 || removedIndex < 0 || removedDiffIndex < 0) return;
  const char* removedDiff = removedDiffIndex == SPACER_DIFF_NA ? "NA" : SPACER_DIFFS[removedDiffIndex];
  sendOperation(String("ACT:SPACER:") + side + ":" + (spacerUp ? "UP" : "DOWN") + ":" +
                SPACER_THICKNESSES[spacerIndex] + ":" + SPACER_THICKNESSES[removedIndex] + ":" + diff + ":" + removedDiff, HOME);
}

// 差のページで差を選んだ(版 22)。外す差なら覚えて入れる厚さのページへ、入れる差なら記録する。
void pickSpacerDiff(int index) {
  if (spacerDiffRemoved) {
    removedDiffIndex = index;
    spacerPickRemoved = false;
    screen = SPACER_PICK;
    return;
  }
  sendSpacer(index == SPACER_DIFF_NA ? "NA" : SPACER_DIFFS[index]);
}

// 厚さのページの札(版 15)。タブの段の左の端に「外した」「入れた」。
// 2026-12-02(人の指摘「文字が小さく、今外したスペーサーを選ぶと気づきにくい」): 札をページの色で塗り、右の列の上に大きな案内を出す。
void drawSpacerPickLabel() {
  const int top = HEADER_H + GAP;
  uint16_t pickColor = spacerPickRemoved ? C_PICK_OUT : C_OP;
  M5.Display.fillRoundRect(GAP, top, SPACER_PICK_LABEL_W, 80, 18, pickColor);
  M5.Display.setTextColor(C_TEXT);
  M5.Display.setTextDatum(middle_center);
  drawFittedString(spacerPickRemoved ? "外す" : "入れる", &fonts::lgfxJapanGothicP_40, 1.0f,
                   GAP + SPACER_PICK_LABEL_W / 2, top + 40, SPACER_PICK_LABEL_W - 12);
  drawSpacerPickGuide();
}

// 右の列の上の案内(2026-12-02)。ページの色の太い枠に、どちらの厚さを選ぶのかを大きく出す。
// 入れた厚さのページでは、いま選んだ外した厚さも出す(選び間違えに気づけるように)。押しても何も起きない(ボタンではない)。
void drawSpacerPickGuide() {
  const int w = 300;
  const int x = M5.Display.width() - GAP - w;
  const int y = HEADER_H + GAP;
  const int h = SPACER_GUIDE_H;
  const int cx = x + w / 2;
  const int maxW = w - 40;
  uint16_t pickColor = spacerPickRemoved ? C_PICK_OUT : C_OP;
  for (int i = 0; i < 6; ++i) M5.Display.drawRoundRect(x + i, y + i, w - i * 2, h - i * 2, 18 - i, pickColor);
  M5.Display.setTextDatum(middle_center);
  M5.Display.setTextColor(spacerPickRemoved ? C_MSG_WARN_TEXT : C_TEXT);
  drawFittedString(spacerPickRemoved ? "外す" : "入れる", &fonts::lgfxJapanGothicP_40, 1.7f, cx, y + 75, maxW);
  M5.Display.setTextColor(C_TEXT);
  drawFittedString("スペーサーの", &fonts::lgfxJapanGothicP_36, 1.0f, cx, y + 150, maxW);
  drawFittedString("厚さを選ぶ", &fonts::lgfxJapanGothicP_36, 1.0f, cx, y + 200, maxW);
  M5.Display.setTextColor(C_SUBTEXT);
  if (spacerPickRemoved) {
    drawFittedString("（いま外すもの）", &fonts::lgfxJapanGothicP_28, 1.0f, cx, y + 250, maxW);
    drawFittedString("次に、表示との差", &fonts::lgfxJapanGothicP_28, 1.0f, cx, y + 325, maxW);
  } else {
    drawFittedString("（いま入れるもの）", &fonts::lgfxJapanGothicP_28, 1.0f, cx, y + 250, maxW);
    if (removedIndex >= 0) {
      // 2026-12-03: 押せるのは外すより厚い(上げる)・薄い(下げる)ものだけ(spacerThickSelectable)なので、その旨も出す。
      M5.Display.setTextColor(C_MSG_WARN_TEXT);
      drawFittedString(String("外す：") + SPACER_THICKNESSES[removedIndex], &fonts::lgfxJapanGothicP_32, 1.0f, cx, y + 300, maxW);
      M5.Display.setTextColor(C_SUBTEXT);
      drawFittedString(spacerUp ? "より厚いものから選ぶ" : "より薄いものから選ぶ", &fonts::lgfxJapanGothicP_28, 1.0f, cx, y + 342, maxW);
    }
  }
  M5.Display.setTextColor(C_TEXT);
  M5.Display.setTextDatum(middle_left);
}

// 版 27: 番号が入っていない間の数字の画面・確かめの画面のボタン。決定・はいだけが送る(返事は handleLine)。
void activateSerialEntry(const Button& b) {
  switch (b.id) {
    case B_KEY_DIGIT:
      if ((int)serialDigits.length() < SERIAL_MAX_DIGITS) serialDigits += (char)('0' + b.value);
      break;
    case B_KEY_DEL:
      if (serialDigits.length()) serialDigits.remove(serialDigits.length() - 1);
      break;
    case B_KEY_CLEAR: serialDigits = ""; break;
    case B_SERIAL_DECIDE:
      if (serialDigits.length()) sendCommand("SERIAL:" + serialDigits, HOME);
      break;
    case B_SERIAL_YES: sendCommand("SERIAL:" + serialDigits + ":CONTINUE", HOME); break;
    case B_SERIAL_NO:
      serialEntry = SE_KEYPAD;   // 送らない。打った数字は残す
      setMessage(MSG_INFO, "番号を入れ直してください", "");
      break;
    case B_BACK: serialEntry = SE_GUIDE; break;   // 案内の画面へ(打った数字は残す)
    default: return;
  }
  dirty = true;
}

void activate(const Button& b) {
  if (serialMissingShown()) {
    activateSerialEntry(b);
    return;
  }
  switch (b.id) {
    // 発振器(版 6)。今の画面のまま送る(1 画面目でもノズルの画面でも同じ行。区切るかどうかは PC が決める)。
    case B_PHASE:  sendCommand(String("PHASE:") + PHASE_CODES[b.value], screen); break;
    // DC のボタン(版 12)。位相のボタンと同じく今の画面のまま送る。
    case B_DC:     sendCommand(String("PHASE:") + DC_CODES[b.value], screen); break;
    // バルブを動かす(版 6)。測っていれば PC が止めて保存する。操作の画面へ。
    case B_VALVE:  sendCommand("VALVE", OPS); break;
    case B_STOP:   sendCommand("STOP", HOME); break;
    // 判定(版 13)。PC が止めて保存し、結果を JUDGE: で返す(届いたら結果の画面へ)。それまで 1 画面目のまま。
    case B_JUDGE:  sendCommand("JUDGE", HOME); break;
    // 一時停止(版 18)。画面は変えない(合わせている途中ならそのまま。再開は発振器のボタン)。
    case B_PAUSE:  sendCommand("PAUSE", screen); break;
    case B_CLOSE:  screen = HOME; break;
    // 版 26: 判定の結果の画面の「波形がおかしい」→ 側と使えない値を選ぶ画面。側は毎回選び直す。
    case B_WAVE_BAD:  waveSide = -1; screen = WAVE_BAD; break;
    case B_WAVE_SIDE: waveSide = b.value; break;
    // 使えない値を押したら送る(:MOVED は付けない)。PC は波形異常の行と手順外の手直し(始め)を書く。1 画面目(手直し中)へ。
    case B_WAVE_VALUE:
      if (waveSide < 0) break;
      sendCommand(String("ACT:WAVEBAD:") + WAVE_SIDE_CODES[waveSide] + ":" + WAVE_VALUE_CODES[b.value], HOME);
      break;
    // ①の画面の「最大流量の確認へ進む」(2026-12-03)。PC には送らない(②も画面の位置は HOME のまま)。
    // 2026-12-04(人の要望と選択): ①②の画面の右上の「③」の枠 → 確かめの画面。「はい、③へ進む」で①②を飛ばして 1 画面目へ。
    // どちらも PC には送らない(パネルだけが覚える。台帳にも残さない)。
    case B_SKIP_GATES: screen = SKIP_CONFIRM; break;
    case B_SKIP_YES:
      gatesSkipped = true;
      screen = HOME;
      setMessage(MSG_OK, "①②を飛ばしました",
                 "着磁・減磁・スペーサーを記録すると、ノズルの確認（①）からに戻ります");
      break;
    case B_TO_FLOW:
      flowGateChosen = true;
      setMessage(MSG_OK, "最大流量を確かめてください", "PC・CR の位相2 を続けて測ります");
      break;
    // 最大流量を確認した(版 14)。PC が止めて保存し(止めた測定ならそれを読み)、結果を MAXFLOW: で返す。それまで②のまま。
    case B_FLOW_DONE: sendCommand("ACT:MAXFLOW:DONE", HOME); break;
    // 再調整の画面(版 24)は REMEASURE:OPS で 1 画面目へ(PC が止める前の位相で測り始める)。
    case B_REMEASURE:
      if (screen == OPS) sendCommand("REMEASURE:OPS", HOME);
      else sendCommand("REMEASURE", screen);   // ノズル・ちょんちょん・②の画面のまま
      break;
    // ちょんちょんで合わせた(版 11)。PC は測っていれば止めて保存し、ノズルの確認を最初からにする。1 画面目(確認の画面)へ。
    case B_TAP_DONE: sendOperation("ACT:DEMAG:TAP:DONE", HOME); break;
    case B_ALIGNED: sendOperation(String("ACT:NOZZLE:") + side + ":DONE", HOME); break;
    // 見ただけ(版 9)。ノズルは動かしていない。「合わせた」と同じく 1 画面目へ。
    case B_CHECKED: sendOperation(String("ACT:NOZZLE:") + side + ":CHECK", HOME); break;
    // 合わせられない(版 16)。PC は測っていれば止めて保存し、確認は済んだことにしない。操作の画面へ(着磁・減磁・スペーサーを選ぶ)。
    case B_FAILED: sendOperation(String("ACT:NOZZLE:") + side + ":FAIL", OPS); break;
    // ちょんちょんで合わせられない(版 17)。波形を見てスペーサーなどを変えると決めたとき。PC は測っていれば止めて保存し、
    // 減磁(ちょんちょん)の行を書く(①は最初から)。操作の画面へ(次の操作を選ぶ)。
    case B_TAP_FAILED: sendOperation("ACT:DEMAG:TAP:FAIL", OPS); break;
    case B_MAG:  sendOperation("ACT:MAG", HOME); break;
    // 手順外の手直しを始める・終えた(版 19)。PC は測っていれば止めて保存し、指令信号も止める。どちらも 1 画面目へ
    // (始めたら手直し中の 1 画面目、終えたらノズルの確認の画面)。
    case B_REWORK_START: sendOperation("ACT:REWORK:START", HOME); break;
    case B_REWORK_DONE:  sendOperation("ACT:REWORK:DONE", HOME); break;
    // 測定中に動かした印の切り替え(版 5。版 6 で操作の画面へ移した)。
    // 版 7: 入れたあとに何をするかを下の帯に出す(2026-11-27 人の指摘「そのあと何をするのか分かりづらい」)。
    case B_MOVED:
      movedMark = !movedMark;
      if (movedMark)
        setMessage(MSG_WARN, "次に、測定中にしてしまった操作を選んでください",
                   "例：測定中に減磁をしたら、ここで「減磁」を選んで記録します。その記録に「測定中に動かした」が付きます");
      else
        setMessage(MSG_INFO, "「測定中に動かした」を外しました", "");
      break;
    case B_DEMAG: screen = DEMAG; break;
    // ノズルを選んだ時点で合わせ始めを記録し、合わせる画面へ(版 6)。
    case B_NOZ_P: side = 'P'; sendOperation("ACT:NOZZLE:P:START", NOZZLE); break;
    case B_NOZ_R: side = 'R'; sendOperation("ACT:NOZZLE:R:START", NOZZLE); break;
    case B_SPC_P: screen = SPACER; side = 'P'; break;
    case B_SPC_R: screen = SPACER; side = 'R'; break;
    // 版 23: 判定が合格になっていなければ確認の画面へ(何も送らない)。「それでも完了する」は DONE:FORCE。
    case B_DONE:
      if (judgeOk) sendCommand("DONE", HOME);
      else screen = DONE_CONFIRM;
      break;
    case B_FORCE_DONE: sendCommand(judgeOk ? "DONE" : "DONE:FORCE", HOME); break;
    // 取消の確認を開いたら、PC から今の対象が届くまで「はい」を押せなくする(古い対象を出さないため)。
    // シリアル番号が入っていない(PC が LAST:X: で知らせている)ときは確認を開かず、ほかの断りと同じく理由を出す(2026-11-27 人の指摘)。
    case B_UNDO:
      if (lastRecordKnown && lastRecordKind == 'X') { showRefusal(lastRecordText, "取り消せません"); break; }
      lastRecordKnown = false;
      screen = UNDO_CONFIRM;
      break;
    case B_BACK:
      // ノズルの画面の「戻る」は押し間違い: 合わせ始めを取り消して操作の画面へ(版 6)。
      // 版 10: 確認の画面から来たとき(両方を確かめる前)は確認の画面へ。
      if (screen == NOZZLE) { sendCommand(String("ACT:NOZZLE:") + side + ":CANCEL", nozzleReturnScreen()); break; }
      // 版 11: ちょんちょんの画面の「戻る」も押し間違い: 合わせ始めを取り消して操作の画面へ。
      if (screen == TAP) { sendCommand("ACT:DEMAG:TAP:CANCEL", OPS); break; }
      // 版 26: 波形がおかしいの選ぶ画面は、判定の結果の画面へ戻る(何も送らない)。
      if (screen == WAVE_BAD) { screen = RESULT; break; }
      // 厚さ・差のページは 1 つ前のページへ(版 20: 差 → 入れた厚さ → 外した厚さ → 向き)。減磁・スペーサーは操作の画面へ(版 6)。
      // 操作の画面は 1 画面目へ(ノズルの確認が済む前なら①)。
      // 版 22: 入れる差 → 入れる厚さ → 外す差 → 外す厚さ → 向き。警告の画面は入れる厚さへ。
      if ((screen == SPACER_DIFF && !spacerDiffRemoved) || screen == SPACER_WARN) { screen = SPACER_PICK; spacerPickRemoved = false; break; }
      if (screen == SPACER_PICK && !spacerPickRemoved) { screen = SPACER_DIFF; spacerDiffRemoved = true; break; }
      if (screen == SPACER_DIFF && spacerDiffRemoved) { screen = SPACER_PICK; spacerPickRemoved = true; break; }
      screen = screen == SPACER_PICK ? SPACER
             : (screen == DEMAG || screen == SPACER) ? OPS : HOME;
      break;
    case B_NO:    screen = HOME; break;
    case B_FULL:  sendOperation("ACT:DEMAG:FULL", HOME); break;
    // 版 11: ちょんちょんは選んだ時点で合わせ始めを記録し、波形を見ながら合わせる画面へ。
    case B_TAP:   sendOperation("ACT:DEMAG:TAP:START", TAP); break;
    case B_UP:
    case B_DOWN:
      spacerUp = b.id == B_UP;
      if (spacerIndex >= 0) spacerTab = spacerTabOf(spacerIndex);   // 前回の厚さのタブを開く
      spacerPickRemoved = true;   // 版 15: まず外した厚さ
      removedIndex = -1;
      removedDiffIndex = -1;      // 版 22
      screen = SPACER_PICK;
      break;
    case B_TAB:   spacerTab = b.value; break;
    case B_THICK:
      // 版 15: 外した厚さを選んだら入れた厚さのページへ(同じタブのまま)。
      // 版 22: 外す厚さを選んだら外す差のページへ(そのあと入れる厚さのページ)。
      if (spacerPickRemoved) { removedIndex = b.value; spacerDiffRemoved = true; screen = SPACER_DIFF; break; }
      // 版 20: 入れた厚さを選んだら差のページへ(版 15〜19 はここで記録した)。
      spacerIndex = b.value;
      spacerDiffRemoved = false;
      // 2026-12-03(人の指摘): 向きと厚さが合わなければ、差のページへ進まず警告の画面へ。
      screen = spacerDirectionMatches() ? SPACER_DIFF : SPACER_WARN;
      break;
    // 警告の画面の直し方(2026-12-03)。どれも送らない。向きを直したら入れる差のページへ(厚さ・外す差は選んだまま)。
    case B_SPC_FLIP:
      spacerUp = !spacerUp;
      spacerDiffRemoved = false;
      screen = spacerDirectionMatches() ? SPACER_DIFF : SPACER_WARN;
      break;
    case B_SPC_REPICK_REMOVED:
      spacerPickRemoved = true;
      screen = SPACER_PICK;
      break;
    case B_SPC_REPICK_INSERTED:
      spacerPickRemoved = false;
      screen = SPACER_PICK;
      break;
    case B_DIFF:  pickSpacerDiff(b.value); break;   // 版 20。版 22: 外す差なら入れる厚さのページへ
    case B_NOT_MEASURED: pickSpacerDiff(SPACER_DIFF_NA); break;
    case B_YES:   sendCommand("UNDO", HOME); break;
    default: return;
  }
  dirty = true;
}

// 画面を元の明るさに戻す。
void wake(unsigned long now) {
  lastTouchAt = now;
  if (!dimmed) return;
  dimmed = false;
  M5.Display.setBrightness(normalBrightness);
}

// 押した所で色を変え、同じボタンの上で指を離したら確定する(押したまま外へずらせば取りやめ)。
// 暗いときの最初のタッチは明るくするだけで、ボタンとしては受け付けない(暗い画面を触って誤って記録しないため)。
// 版 6 で、触れても測定は止めないことにした(HOLD をなくした。止めるのは「バルブを動かす」と測定停止)。
// 2026-12-02: ボタンを確定してから TOUCH_GUARD_MS の間に触れ始めたタッチは、離すまで丸ごと受け付けない(押した色も付けない)。
// 版 27: 「シリアル番号を入れてください」の案内に触れたら数字の画面を出す(暗い画面を明るくするだけの最初の触れでも。
// 開くだけで記録はしないため)。その触れはボタンとしては使わない(離した所の数字を打たないよう、確定の直後と同じ扱いにする)。
// 版 26 まではここで PC に FOCUS:SERIAL を送ってアプリを前に出してもらっていた(人の選択でやめた)。
bool openSerialKeypad(unsigned long now) {
  if (!serialMissingShown() || serialEntry != SE_GUIDE) return false;
  serialEntry = SE_KEYPAD;
  pressedIndex = -1;
  lastActivateAt = now;
  activatedOnce = true;
  setMessage(MSG_INFO, "シリアル番号を打って「決定」を押してください", "");
  dirty = true;
  return true;
}

void handleTouch(unsigned long now) {
  if (M5.Touch.getCount() == 0 && pressedIndex < 0) return;
  if (M5.Touch.getCount() > 0 && !dimmed) lastTouchAt = now;   // 押している間は暗くしない
  auto t = M5.Touch.getDetail();
  if (t.wasPressed()) {
    if (openSerialKeypad(now)) {
      wake(now);
      return;
    }
    if (dimmed) {
      wake(now);
      return;
    }
    if (activatedOnce && now - lastActivateAt < TOUCH_GUARD_MS) return;   // 確定の直後の 2 回目の触れ
    pressedIndex = hitTest(t.x, t.y);
    if (pressedIndex >= 0) redrawButton(pressedIndex);
  } else if (t.wasReleased()) {
    int released = hitTest(t.x, t.y);
    int pressed = pressedIndex;
    pressedIndex = -1;
    if (pressed < 0) return;
    if (released == pressed) {
      Button b = buttons[pressed];   // activate の中で並びが変わっても読めるよう写しを渡す
      lastActivateAt = now;
      activatedOnce = true;
      activate(b);
    }
    else redrawButton(pressed);
  }
}

// ---- 本体 ---------------------------------------------------------------
void setupColors() {
  auto& d = M5.Display;
  C_BG = d.color565(0x16, 0x1B, 0x26);
  C_HEADER = d.color565(0x0B, 0x0F, 0x17);
  C_TEXT = TFT_WHITE;
  C_SUBTEXT = d.color565(0xB8, 0xC0, 0xCC);
  C_OP = d.color565(0x25, 0x63, 0xC9);
  C_DONE = d.color565(0x22, 0x8B, 0x4A);
  C_UNDO = d.color565(0xB0, 0x63, 0x1E);
  C_BACK = d.color565(0x55, 0x5D, 0x6B);
  C_SELECTED = d.color565(0xF2, 0xC2, 0x30);
  C_UNSELECTED = d.color565(0x3A, 0x47, 0x5C);
  C_DISABLED = d.color565(0x30, 0x35, 0x3F);
  C_DISABLED_TEXT = d.color565(0x78, 0x7F, 0x8A);
  C_PRESSED = d.color565(0xE6, 0xEE, 0xFA);
  C_YES = d.color565(0xC0, 0x39, 0x2B);
  C_MSG_INFO = d.color565(0x2B, 0x33, 0x42);
  C_MSG_OK = d.color565(0x1D, 0x6B, 0x3A);
  C_MSG_WARN = d.color565(0x9A, 0x63, 0x00);
  C_MSG_ERROR = d.color565(0x9B, 0x25, 0x25);
  C_MSG_WARN_TEXT = d.color565(0xF2, 0xC2, 0x30);
  // 版 6(仮。実物で見て直す): 発振器の PC は青、CR は紫、バルブを動かすは落ち着いた灰青。
  C_PC = d.color565(0x25, 0x63, 0xC9);
  C_CR = d.color565(0x7A, 0x4F, 0xC0);
  C_VALVE = d.color565(0x4B, 0x5A, 0x73);
  // スペーサーの外した厚さのページの色(2026-12-02)。前回の厚さの印(C_SELECTED の明るい黄色)と見分けられる暗さにする。
  C_PICK_OUT = d.color565(0x9A, 0x63, 0x00);
  // 手順外の手直し(版 19)。ほかの操作の青と分ける茶色。手直し中の帯も同じ色。
  C_REWORK = d.color565(0x8A, 0x4B, 0x2A);
  // 次の操作の指示の帯(版 25)。知らせの色(緑・黄土・赤・灰)と見分ける紺。2 行目は少し落とした水色。
  C_ADVICE = d.color565(0x1E, 0x3A, 0x8A);
  C_ADVICE_TEXT = d.color565(0xC8, 0xD8, 0xF5);
}

// 無線用チップ ESP32-C6 の電源を切って入れ直す(WIFI_CHIP_POWER_* の説明)。WiFi を始める前に 1 回だけ呼ぶ。
// I/O 拡張チップに書けなくても止めない(Wi-Fi を始めて、だめなら「Wi-Fi なし」になるだけ。USB では使える)。
void wifiChipPowerCycle() {
  auto& expander = M5.getIOExpander(WIFI_CHIP_POWER_EXPANDER);
  expander.setDirection(WIFI_CHIP_POWER_PIN, true);   // 出力(M5GFX の設定と同じ。念のため)
  wifiPowerOffOk = expander.digitalWrite(WIFI_CHIP_POWER_PIN, false);
  delay(WIFI_CHIP_OFF_MS);
  wifiPowerOnOk = expander.digitalWrite(WIFI_CHIP_POWER_PIN, true);
  wifiPowerReadback = expander.getWriteValue(WIFI_CHIP_POWER_PIN);
  delay(WIFI_CHIP_BOOT_MS);
}

void setup() {
  Serial.setTxBufferSize(2048);
  Serial.setRxBufferSize(1024);
  Serial.begin(115200);
  Serial.setTxTimeoutMs(0);   // PC が読んでいなくても画面を止めない

  auto cfg = M5.config();
  M5.begin(cfg);
  // 横置きにする(Tab5 の画面は縦長が基準)
  if (M5.Display.width() < M5.Display.height()) M5.Display.setRotation((M5.Display.getRotation() + 1) % 4);
  if (FLIP_LANDSCAPE) M5.Display.setRotation((M5.Display.getRotation() + 2) % 4);
  setupColors();
  updatePhaseLabels();
  uint8_t brightness = M5.Display.getBrightness();
  if (brightness > DIM_BRIGHTNESS) normalBrightness = brightness;

  usbConnected = (bool)Serial;
  lastUsbSeenAt = millis();
  writeUsb("DIAG_BOOT:1");
  readBattery();
  setMessage(MSG_INFO, "起動しました", "Wi-Fi を始めています…");
  drawScreen();

  // C6 を前の状態から始めさせる(本体だけが再起動したとき、C6 が前の状態のまま残らないように。2026-11-17)。
  wifiChipPowerCycle();

  // Wi-Fi の親機を始める(無線用チップ ESP32-C6 を経由。ピンはボード M5Tab5 の設定にある)。
  // 始められなくても USB では使える。
  // ゲートウェイは 0.0.0.0 にして、PC へ「この先にインターネットがある」と知らせない(DHCP でルーターを渡さない)。
  // 渡すと、PC がふだんのインターネットの通信を Tab5 へ流してしまうことがある。DNS も渡さない。
  unsigned long wifiBeginAt = millis();
  WiFi.onEvent([](arduino_event_id_t, arduino_event_info_t) { stationLeft = true; }, ARDUINO_EVENT_WIFI_AP_STADISCONNECTED);
  WiFi.mode(WIFI_AP);
  wifiStarted = WiFi.softAPConfig(PANEL_IP, IPAddress(0, 0, 0, 0), IPAddress(255, 255, 255, 0)) &&
                WiFi.softAP(WIFI_SSID, WIFI_PASSWORD);
  wifiStartMs = millis() - wifiBeginAt;
  if (wifiStarted) {
    server.begin();
    server.setNoDelay(true);
    setMessage(MSG_INFO, "起動しました", String("PC のアプリを起動すると、USB か Wi-Fi（") + WIFI_SSID + "）でつながります");
  } else {
    setMessage(MSG_WARN, "Wi-Fi を始められませんでした", "USB ケーブルでつなげば使えます");
  }
  lastBatteryAt = lastTouchAt = millis();
  dirty = true;
}

void loop() {
  M5.update();
  unsigned long now = millis();

  // 受信があれば、その時点で USB は生きている。
  bool seen = (bool)Serial || Serial.available() > 0;
  if (seen) {
    lastUsbSeenAt = now;
    if (!usbConnected) {
      usbConnected = true;
      if (lostShown && currentPath == PATH_NONE) {
        lostShown = false;
        setMessage(MSG_INFO, "USB がつながりました", "PC のアプリが自動で確かめ直すと、操作できるようになります");
      }
      dirty = true;
    }
  } else if (usbConnected && now - lastUsbSeenAt >= DISCONNECT_CONFIRM_MS) {
    usbConnected = false;
    if (currentPath == PATH_USB) pathLost(PATH_USB);
    dirty = true;
  }

  readUsb();
  readWifi();
  if (currentPath == PATH_WIFI && !wifiClientAlive()) pathLost(PATH_WIFI);
  returnHomeWhileSerialMissing();   // 画面の位置を送る前に戻す(PC に HOME が届くように)
  reportSelection(now);

  // 定期応答は今の道にだけ送る(PC はこれが 1 秒止まると操作を受け付けない)。
  if (now - lastFrameAt >= FRAME_INTERVAL_MS) {
    lastFrameAt = now;
    if (currentPath != PATH_NONE) {
      char frame[48];
      snprintf(frame, sizeof(frame), "DIAG_FRAME:%lu:%lu", ++frameSequence, now);
      writeLine(currentPath, frame);
    }
  }

  if (now - lastBatteryAt >= BATTERY_INTERVAL_MS) {
    lastBatteryAt = now;
    readBattery();
    if (currentPath != PATH_NONE) sendBattery(currentPath);
  }

  if (pendingLine.length() && now - pendingAt >= REPLY_TIMEOUT_MS) {
    setStickyMessage(MSG_WARN, "PC から返事がありません：" + describe(pendingLine), "記録されたか PC のアプリの画面で確かめてください（自動では送り直しません）");
    pendingLine = "";
  }

  handleTouch(now);
  // 版 6: 測っている間とノズルの画面にいる間は暗くしない(暗いときの最初のタッチは記録されないので、
  // 「バルブを動かす」「合わせた」が効かないことを避ける)。測り終わってから 60 秒で暗くする。
  // 版 14: DC で測っている間と、最大流量の確認(②)の画面にいる間も暗くしない。
  if (measuringPhase >= 0 || measuringDc >= 0 || aligningScreen() || maxFlowGateShown()) {
    lastTouchAt = now;
    if (dimmed) wake(now);
  }
  if (!dimmed && pressedIndex < 0 && now - lastTouchAt >= DIM_AFTER_MS) {
    dimmed = true;
    M5.Display.setBrightness(DIM_BRIGHTNESS);
  }
  // 版 25: 知らせを出してから 3 秒たったら、指示に戻すために 1 回描き直す。
  if (!messageExpiredDrawn && messageTitle.length() && !messageSticky && now - messageAt >= ADVICE_AFTER_MS) {
    messageExpiredDrawn = true;
    if (adviceTitle.length() && footerShown()) dirty = true;
  }
  if (dirty && pressedIndex < 0) drawScreen();
  delay(5);
}
