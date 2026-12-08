#include "bms_video.h"

#include <errno.h>
#include <stdbool.h>
#include <string.h>

#define WIN32_LEAN_AND_MEAN
#include <windows.h>

#include <libavcodec/avcodec.h>
#include <libavformat/avformat.h>
#include <libavutil/common.h>
#include <libavutil/log.h>
#include <libavutil/mathematics.h>
#include <libavutil/mem.h>
#include <libswscale/swscale.h>

static const AVRational media_time_base = {1, 10000000};
static const AVRational second_time_base = {1, 1};
static INIT_ONCE log_init = INIT_ONCE_STATIC_INIT;

typedef struct BmsVideoDecoder {
    char *path;
    AVFormatContext *format;
    AVCodecContext *codec;
    AVStream *stream;
    AVPacket *packet;
    AVFrame *current;
    AVFrame *next;
    AVFrame *bgra;
    SwsContext *scaler;
    AVIOInterruptCB active_interrupt;
    AVRational time_base;
    AVRational guessed_frame_rate;
    int64_t origin_pts;
    int64_t current_pts;
    int64_t next_pts;
    int64_t serial;
    int64_t bgra_serial;
    bool draining;
    bool eof;
    bool timestamp_seekable;
    bool explicit_pts;
} BmsVideoDecoder;

static BOOL CALLBACK configure_ffmpeg_log(PINIT_ONCE init, PVOID parameter, PVOID *context)
{
    (void)init;
    (void)parameter;
    (void)context;
    // アプリ同梱の FFmpeg が正常な素材の解析時に警告を stderr へ繰り返し出力するのを抑える。
    av_log_set_level(AV_LOG_ERROR);
    return TRUE;
}

static bool is_cancelled(AVIOInterruptCB interrupt)
{
    return interrupt.callback && interrupt.callback(interrupt.opaque);
}

static int interrupt_input(void *opaque)
{
    BmsVideoDecoder *decoder = opaque;
    return is_cancelled(decoder->active_interrupt);
}

static void close_input(BmsVideoDecoder *decoder)
{
    avcodec_free_context(&decoder->codec);
    avformat_close_input(&decoder->format);
}

static int open_input(BmsVideoDecoder *decoder, AVIOInterruptCB interrupt)
{
    if (is_cancelled(interrupt))
        return AVERROR_EXIT;

    decoder->format = avformat_alloc_context();
    if (!decoder->format)
        return AVERROR(ENOMEM);

    // FFmpeg は I/O にコールバックを複写するため、寿命の長い native 側の窓口を渡す。
    decoder->format->interrupt_callback = (AVIOInterruptCB){interrupt_input, decoder};
    decoder->format->error_recognition = AV_EF_EXPLODE;
    int result = avformat_open_input(&decoder->format, decoder->path, NULL, NULL);
    if (result < 0)
        return result;

    // MPEG-PS は PES にない PTS を DTS から補うと、シーク前後で表示時刻がずれる。
    // PES の PTS を時刻の基準とし、欠落分は復号後の表示順と期間で補う。
    decoder->timestamp_seekable = !(decoder->format->iformat->flags & AVFMT_NOTIMESTAMPS);
    decoder->explicit_pts = !decoder->timestamp_seekable || strcmp(decoder->format->iformat->name, "mpeg") == 0;
    if (decoder->explicit_pts)
        decoder->format->flags |= AVFMT_FLAG_NOFILLIN;

    result = avformat_find_stream_info(decoder->format, NULL);
    if (result < 0)
        return result;

    const AVCodec *codec = NULL;
    result = av_find_best_stream(decoder->format, AVMEDIA_TYPE_VIDEO, -1, -1, &codec, 0);
    if (result < 0)
        return result;

    decoder->stream = decoder->format->streams[result];
    decoder->time_base = decoder->stream->time_base;
    if (decoder->time_base.num <= 0 || decoder->time_base.den <= 0)
        return AVERROR_INVALIDDATA;

    decoder->guessed_frame_rate = av_guess_frame_rate(decoder->format, decoder->stream, NULL);

    decoder->codec = avcodec_alloc_context3(codec);
    if (!decoder->codec)
        return AVERROR(ENOMEM);

    result = avcodec_parameters_to_context(decoder->codec, decoder->stream->codecpar);
    if (result < 0)
        return result;

    decoder->codec->pkt_timebase = decoder->time_base;
    decoder->codec->err_recognition = AV_EF_EXPLODE;
    return avcodec_open2(decoder->codec, codec, NULL);
}

static int send_next_packet(BmsVideoDecoder *decoder, AVIOInterruptCB interrupt, bool need_keyframe)
{
    for (;;) {
        if (is_cancelled(interrupt))
            return AVERROR_EXIT;

        int result = av_read_frame(decoder->format, decoder->packet);
        if (result == AVERROR_EOF) {
            decoder->draining = true;
            // B フレームなど、復号器内に残った映像を受け取り切る。
            return avcodec_send_packet(decoder->codec, NULL);
        }
        if (result < 0)
            return result;

        bool is_video = decoder->packet->stream_index == decoder->stream->index;
        bool usable = is_video && (!need_keyframe || (decoder->packet->flags & AV_PKT_FLAG_KEY));
        if (usable) {
            if (decoder->packet->flags & AV_PKT_FLAG_CORRUPT)
                result = AVERROR_INVALIDDATA;
            else
                result = avcodec_send_packet(decoder->codec, decoder->packet);
        }
        av_packet_unref(decoder->packet);
        if (usable)
            return result;
    }
}

static int receive_frame(BmsVideoDecoder *decoder, AVIOInterruptCB interrupt, bool need_keyframe)
{
    for (;;) {
        if (is_cancelled(interrupt))
            return AVERROR_EXIT;

        int result = avcodec_receive_frame(decoder->codec, decoder->next);
        if (result >= 0) {
            if (decoder->next->decode_error_flags || (decoder->next->flags & AV_FRAME_FLAG_CORRUPT))
                return AVERROR_INVALIDDATA;
            return 0;
        }
        if (result != AVERROR(EAGAIN))
            return result;
        if (decoder->draining)
            return AVERROR_INVALIDDATA;

        result = send_next_packet(decoder, interrupt, need_keyframe);
        if (result < 0)
            return result;
        need_keyframe = false;
    }
}

static int64_t presentation_timestamp(const BmsVideoDecoder *decoder)
{
    if (!decoder->explicit_pts && decoder->next->best_effort_timestamp != AV_NOPTS_VALUE)
        return decoder->next->best_effort_timestamp;
    return decoder->next->pts;
}

static void advance_frame(BmsVideoDecoder *decoder)
{
    AVFrame *previous = decoder->current;
    decoder->current = decoder->next;
    decoder->next = previous;
    av_frame_unref(decoder->next);
    decoder->current_pts = decoder->next_pts;
    decoder->next_pts = AV_NOPTS_VALUE;
    ++decoder->serial;
}

static void reset_frames(BmsVideoDecoder *decoder)
{
    decoder->draining = false;
    decoder->eof = false;
    decoder->next_pts = AV_NOPTS_VALUE;
    av_frame_unref(decoder->current);
    av_frame_unref(decoder->next);
}

static int read_first_frame(BmsVideoDecoder *decoder, AVIOInterruptCB interrupt, bool from_start)
{
    int result = receive_frame(decoder, interrupt, !from_start);
    if (result < 0)
        return result;

    decoder->next_pts = presentation_timestamp(decoder);
    if (!from_start) {
        // シーク後のキーフレームに PTS がなければ、時刻が確定するフレームまで進める。
        while (decoder->next_pts == AV_NOPTS_VALUE) {
            result = receive_frame(decoder, interrupt, false);
            if (result < 0)
                return result;
            decoder->next_pts = presentation_timestamp(decoder);
        }
        return 0;
    }
    if (decoder->next_pts == AV_NOPTS_VALUE) {
        // PTS を持たない映像単体のストリームは、先頭からのフレーム期間で時刻を付ける。
        decoder->next_pts = decoder->stream->start_time;
        if (decoder->next_pts == AV_NOPTS_VALUE)
            decoder->next_pts = 0;
    }
    return 0;
}

static int read_ahead(BmsVideoDecoder *decoder, AVIOInterruptCB interrupt)
{
    if (decoder->eof || decoder->next_pts != AV_NOPTS_VALUE)
        return 0;

    int result = receive_frame(decoder, interrupt, false);
    if (result == AVERROR_EOF) {
        decoder->eof = true;
        return 0;
    }
    if (result < 0)
        return result;

    decoder->next_pts = presentation_timestamp(decoder);
    if (decoder->next_pts == AV_NOPTS_VALUE) {
        // MPEG-1/2 などでは末尾の PTS が省かれる。直前の表示期間を使う。
        int64_t duration = decoder->current->duration;
        if (duration > 0) {
            decoder->next_pts = av_sat_add64(decoder->current_pts, duration);
        } else {
            AVRational rate = decoder->codec->framerate;
            if (rate.num <= 0 || rate.den <= 0)
                rate = decoder->guessed_frame_rate;
            if (rate.num <= 0 || rate.den <= 0)
                return AVERROR_INVALIDDATA;
            AVRational field_duration = av_mul_q(av_inv_q(rate), (AVRational){1, 2});
            decoder->next_pts = av_add_stable(decoder->time_base, decoder->current_pts,
                                              field_duration, 2 + (int64_t)decoder->current->repeat_pict);
        }
    }
    return decoder->next_pts < decoder->current_pts ? AVERROR_INVALIDDATA : 0;
}

static int seek_frame(BmsVideoDecoder *decoder, int64_t target_pts, AVIOInterruptCB interrupt)
{
    int64_t seek_pts = target_pts;
    if (decoder->stream->duration > 0) {
        // コンテナの期間はシークの開始位置だけに使い、表示の終端は復号器の EOF で決める。
        int64_t end_pts = av_sat_add64(decoder->origin_pts, decoder->stream->duration - 1);
        seek_pts = FFMIN(seek_pts, end_pts);
    }

    int result = AVERROR(EINVAL);
    if (decoder->timestamp_seekable && seek_pts > decoder->origin_pts) {
        result = av_seek_frame(decoder->format, decoder->stream->index, seek_pts, AVSEEK_FLAG_BACKWARD);
        if (result >= 0) {
            avcodec_flush_buffers(decoder->codec);
            reset_frames(decoder);
            result = read_first_frame(decoder, interrupt, false);
            if (result >= 0 && decoder->next_pts <= target_pts) {
                advance_frame(decoder);
                return 0;
            }
        }
    }
    if (is_cancelled(interrupt))
        return AVERROR_EXIT;
    if (result == AVERROR(ENOMEM) || result == AVERROR(EIO) || result == AVERROR_EXIT)
        return result;

    // 索引のない映像や DTS でシークする形式では、直前の表示位置を確定できない場合がある。
    // 元の入力位置から同じ映像を復号し、通常再生と同じ表示時刻を得る。
    close_input(decoder);
    reset_frames(decoder);
    result = open_input(decoder, interrupt);
    if (result < 0)
        return result;
    result = read_first_frame(decoder, interrupt, true);
    if (result < 0)
        return result;
    advance_frame(decoder);
    return 0;
}

static int select_frame(BmsVideoDecoder *decoder, int64_t media_ticks, AVIOInterruptCB interrupt)
{
    int64_t relative_pts = av_rescale_q_rnd(FFMAX(media_ticks, 0), media_time_base, decoder->time_base, AV_ROUND_DOWN);
    int64_t target_pts = av_sat_add64(decoder->origin_pts, relative_pts < 0 ? INT64_MAX : relative_pts);
    int result = read_ahead(decoder, interrupt);
    if (result < 0)
        return result;

    // 通常再生では次の映像を保持し、1 秒を超える前進と後退はシークする。
    int64_t second = av_rescale_q(1, second_time_base, decoder->time_base);
    bool large_advance = decoder->timestamp_seekable && !decoder->eof && decoder->next_pts <= target_pts &&
                         av_sat_sub64(target_pts, decoder->current_pts) > second;
    if (target_pts < decoder->current_pts || large_advance) {
        result = seek_frame(decoder, target_pts, interrupt);
        if (result < 0)
            return result;
        result = read_ahead(decoder, interrupt);
        if (result < 0)
            return result;
    }

    while (!decoder->eof && decoder->next_pts <= target_pts) {
        advance_frame(decoder);
        result = read_ahead(decoder, interrupt);
        if (result < 0)
            return result;
    }
    return 0;
}

static int export_frame(BmsVideoDecoder *decoder, BmsVideoFrame *out_frame)
{
    AVFrame *bgra = decoder->bgra;
    if (decoder->bgra_serial != decoder->serial) {
        if (bgra->width != decoder->current->width || bgra->height != decoder->current->height) {
            av_frame_unref(bgra);
            bgra->format = AV_PIX_FMT_BGRA;
            bgra->width = decoder->current->width;
            bgra->height = decoder->current->height;
            int result = av_frame_get_buffer(bgra, 0);
            if (result < 0)
                return result;
        }
        int result = sws_scale_frame(decoder->scaler, bgra, decoder->current);
        if (result < 0)
            return result;
        decoder->bgra_serial = decoder->serial;
    }
    *out_frame = (BmsVideoFrame){bgra->data[0], bgra->width, bgra->height, bgra->linesize[0], decoder->serial};
    return 0;
}

int __cdecl bms_video_open(const char *utf8_path, BmsVideoCancel cancel, void *state, void **out_decoder)
{
    if (!out_decoder)
        return AVERROR(EINVAL);
    *out_decoder = NULL;
    if (!utf8_path)
        return AVERROR(EINVAL);

    InitOnceExecuteOnce(&log_init, configure_ffmpeg_log, NULL, NULL);

    BmsVideoDecoder *decoder = av_mallocz(sizeof(*decoder));
    if (!decoder)
        return AVERROR(ENOMEM);

    decoder->path = av_strdup(utf8_path);
    decoder->packet = av_packet_alloc();
    decoder->current = av_frame_alloc();
    decoder->next = av_frame_alloc();
    decoder->bgra = av_frame_alloc();
    decoder->scaler = sws_alloc_context();
    if (!decoder->path || !decoder->packet || !decoder->current || !decoder->next ||
        !decoder->bgra || !decoder->scaler) {
        bms_video_close(decoder);
        return AVERROR(ENOMEM);
    }

    AVIOInterruptCB interrupt = {cancel, state};
    decoder->active_interrupt = interrupt;
    int result = open_input(decoder, interrupt);
    if (result >= 0)
        result = read_first_frame(decoder, interrupt, true);
    if (is_cancelled(interrupt))
        result = AVERROR_EXIT;
    decoder->active_interrupt = (AVIOInterruptCB){0};
    if (result < 0) {
        bms_video_close(decoder);
        return result;
    }

    decoder->origin_pts = decoder->next_pts;
    advance_frame(decoder);
    *out_decoder = decoder;
    return 0;
}

int __cdecl bms_video_read(void *handle, int64_t media_ticks, BmsVideoCancel cancel, void *state, BmsVideoFrame *out_frame)
{
    if (!handle || !out_frame)
        return AVERROR(EINVAL);
    *out_frame = (BmsVideoFrame){0};

    BmsVideoDecoder *decoder = handle;
    AVIOInterruptCB interrupt = {cancel, state};
    if (is_cancelled(interrupt))
        return AVERROR_EXIT;
    decoder->active_interrupt = interrupt;
    int result = select_frame(decoder, media_ticks, interrupt);
    if (result >= 0)
        result = export_frame(decoder, out_frame);
    decoder->active_interrupt = (AVIOInterruptCB){0};
    if (is_cancelled(interrupt)) {
        *out_frame = (BmsVideoFrame){0};
        return AVERROR_EXIT;
    }
    return result;
}

void __cdecl bms_video_close(void *handle)
{
    BmsVideoDecoder *decoder = handle;
    if (!decoder)
        return;

    close_input(decoder);
    sws_free_context(&decoder->scaler);
    av_frame_free(&decoder->bgra);
    av_frame_free(&decoder->next);
    av_frame_free(&decoder->current);
    av_packet_free(&decoder->packet);
    av_free(decoder->path);
    av_free(decoder);
}
