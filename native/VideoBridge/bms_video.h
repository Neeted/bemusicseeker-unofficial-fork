#ifndef BMS_VIDEO_H
#define BMS_VIDEO_H

#include <stdint.h>

typedef int (__cdecl *BmsVideoCancel)(void *state);

typedef struct BmsVideoFrame {
    const uint8_t *pixels;
    int width;
    int height;
    int stride;
    int64_t serial;
} BmsVideoFrame;

// UTF-8 の絶対ファイルパスを開く。失敗時は FFmpeg の負のエラー値を返し、ハンドルを NULL にする。
__declspec(dllexport) int __cdecl bms_video_open(
    const char *utf8_path, BmsVideoCancel cancel, void *state, void **out_decoder);

// 最初の映像を 0 とする 100ns 単位の時刻で、表示中のフレームを取得する。
// 先頭行から並ぶ BGRA のメモリは次の read または close まで有効。同じ表示フレームは同じ serial を返す。
// 取消のコールバックと state の寿命は各呼出し内。同一デコーダーへの呼出しは直列に行う。
__declspec(dllexport) int __cdecl bms_video_read(
    void *decoder, int64_t media_ticks, BmsVideoCancel cancel, void *state, BmsVideoFrame *out_frame);

// デコーダーと FFmpeg の所有資源を解放する。NULL も受け取れる。
__declspec(dllexport) void __cdecl bms_video_close(void *decoder);

#endif
