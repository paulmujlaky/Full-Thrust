#!/bin/sh
# Fetches the recordings the game's sounds are cut from and turns them into data/audio, which git ignores: neither they nor the soundtrack are ours to pass on.
# Needs yt-dlp, ffmpeg, and Kerbal Space Program with the mods Rocket Sound Enhancement (and its default config), Starship Expansion Project and Bluedog Design Bureau.
# KSP_DIR says where that is. The soundtrack is read from soundtrack_files/ if that is there, and left as it is otherwise.
# Names given as arguments make only those sounds.
set -e

cd "$(dirname "$0")/.."

KSP="${KSP_DIR:-/d/SteamLibrary/steamapps/common/Kerbal Space Program}/GameData"
RSE="$KSP/RocketSoundEnhancementDefault/Sounds"
BDB="$KSP/Bluedog_DB/Sounds/KatSounds"
TAPES="external/audio"
EFFECTS="data/audio/effects"
MUSIC="data/audio/music"
WORK="$(mktemp -d)"
ONLY=" $* "

trap 'rm -rf "$WORK"' EXIT

mkdir -p "$TAPES" "$EFFECTS" "$MUSIC"

# Loudness every sound is brought to, so that data/audio/sounds.json alone says how loud it is. No peak reaches full scale, and none is ever limited: that is what makes a rocket sound like a broken microphone.
LOOP_RMS=-22
SHOT_PEAK=-3

# Jobs at once.
AT_ONCE=6
running=0

queue() {

    "$@" &
    running=$((running + 1))

    if [ $running -ge $AT_ONCE ]; then

        wait
        running=0

    fi

}

# tape <id> [from-to in seconds, of a long one]
tape() {

    if [ -n "$(source_of "$1")" ]; then

        return

    fi

    # It is refused now and then for no reason.
    for _ in 1 2 3; do

        yt-dlp -q --no-warnings -f bestaudio ${2:+--download-sections "*$2"} -o "$TAPES/$1.%(ext)s" -- "https://www.youtube.com/watch?v=$1" && return
        sleep 3

    done

    echo "Could not fetch $1."

}

# A recording by its id, or a file by its path.
source_of() {

    if [ -f "$1" ]; then

        echo "$1"

    else

        ls "$TAPES/$1".* 2> /dev/null | grep -v '\.part$' | head -1

    fi

}

wanted() {

    [ "$ONLY" = "  " ] || case "$ONLY" in *" $1 "*) ;; *) return 1 ;; esac

}

# measure <file> <RMS level or Peak level>
measure() {

    ffmpeg -hide_banner -nostdin -i "$1" -af astats=measure_perchannel=none -f null - 2>&1 | sed -n "s/.*$2 dB: *//p" | head -1

}

# gain <file> <RMS level or Peak level> <what it is to be>
gain() {

    awk -v at="$(measure "$1" "$2")" -v to="$3" 'BEGIN { print to - at }'

}

# Takes one <name> <source> <from> <seconds> <seconds of the fade> [filters], and fades its end into its start, so that it comes round without a seam.
seamless() {

    local from

    from=$(source_of "$2")

    if [ -z "$from" ]; then

        echo "$1 has no source: $2"

        return 1

    fi

    ffmpeg -v error -nostdin -y -ss "$3" -t "$4" -i "$from" -filter_complex "[0:a]aformat=sample_rates=48000:channel_layouts=mono,highpass=f=18${6:+,$6},asplit[a][b];[a]atrim=start=$5,asetpts=N/SR/TB[body];[b]atrim=end=$5,asetpts=N/SR/TB[head];[body][head]acrossfade=d=$5:c1=qsin:c2=qsin" -c:a pcm_f32le "$WORK/$1.wav"

}

# Something that goes on.
loop() {

    wanted "$1" && seamless "$@" || return 0

    ffmpeg -v error -nostdin -y -i "$WORK/$1.wav" -af "volume=$(gain "$WORK/$1.wav" "RMS level" $LOOP_RMS)dB" -c:a libvorbis -q:a 6 "$EFFECTS/$1.ogg"

}

# An engine, in three bands that add up to the recording again: the game shifts them against each other as rocket, distance and air ask for.
engine() {

    wanted "$1" && seamless "$@" || return 0

    ffmpeg -v error -nostdin -y -i "$WORK/$1.wav" -filter_complex "volume=$(gain "$WORK/$1.wav" "RMS level" $LOOP_RMS)dB,acrossover=split=90 500:order=4th[deep][body][edge]" -map "[deep]" -c:a libvorbis -q:a 7 "$EFFECTS/$1-deep.ogg" -map "[body]" -c:a libvorbis -q:a 7 "$EFFECTS/$1-body.ogg" -map "[edge]" -c:a libvorbis -q:a 7 "$EFFECTS/$1-edge.ogg"

}

# Something that happens once.
# shot <name> <source> <from> <seconds> <seconds of the fade at its end> [filters]
shot() {

    wanted "$1" || return 0

    local from

    from=$(source_of "$2")

    if [ -z "$from" ]; then

        echo "$1 has no source: $2"

        return

    fi

    ffmpeg -v error -nostdin -y -ss "$3" -t "$4" -i "$from" -af "aformat=sample_rates=48000:channel_layouts=mono,highpass=f=18${6:+,$6},silenceremove=start_periods=1:start_threshold=-36dB,afade=t=in:d=0.004,areverse,afade=t=in:d=$5,areverse" -c:a pcm_f32le "$WORK/$1.wav"
    ffmpeg -v error -nostdin -y -i "$WORK/$1.wav" -af "volume=$(gain "$WORK/$1.wav" "Peak level" $SHOT_PEAK)dB" -c:a libvorbis -q:a 6 "$EFFECTS/$1.ogg"

}

# Music is only made as loud as the rest of it, and left alone otherwise.
# song <name> <file>
song() {

    wanted "$1" || return 0

    [ -f "$2" ] || return 0

    local loudness

    loudness=$(ffmpeg -hide_banner -nostdin -i "$2" -af ebur128 -f null - 2>&1 | sed -n 's/^ *I: *\([-0-9.]*\) LUFS/\1/p' | tail -1)

    ffmpeg -v error -nostdin -y -i "$2" -map 0:a:0 -map_metadata -1 -af "volume=$(awk -v at="$loudness" 'BEGIN { print -16 - at }')dB" -ar 48000 -ac 2 -c:a libvorbis -q:a 4 "$MUSIC/$1.ogg"

}

# Engines, by people whose microphones could take them: Cosmic Perspective, SmarterEveryDay and others.
queue tape F-9ANTobgS0
queue tape ImoQqNyRL8Y
queue tape LFPdIzdlTps
queue tape LrHDILdO_p4
queue tape mPxmLSt5Pp4
queue tape hIpc_YN7YQM
queue tape XGC31lmdS6s
queue tape oTQymcS8ApE
queue tape oWR5tFgJKIQ
queue tape vwP_T8YPTUQ
queue tape lympVENm3Sc
queue tape xJSywgvUh6E
queue tape Wg711EB3FgA
queue tape yY__6lpNnFE
queue tape Uv_CCVvQPO0
queue tape av6Ot6eTWsc

# Pads, gas, weather and wildlife.
queue tape reE62UvBd8I
queue tape AySqC2kU0e8
queue tape 6jxp9g7pY3M
queue tape uTSbxDrZNJ8 600-680
queue tape sx5zj6gxm4k 10-90
queue tape qsNEc3K3TW0 600-680
queue tape bvp71X1Q5gg 120-200
queue tape E-9klFArOyQ 1200-1280
queue tape xTPGii-A2VM
queue tape idaWFYDjBTM
queue tape yYls4mqmP7Q
queue tape xHN3zSp6Ggg
queue tape aExT1qu5qp8

# Explosions and fire: a Falcon 9 on its pad (AMOS-6) from 4 km off, with all that went up after it; Starship SN8 at landing; and a gas flare.
queue tape ms1UN9nWwW0
queue tape amFK58SSphY
queue tape Tkar94QCPNk
wait
running=0

# A rocket that climbs away as it is recorded is turned up by as much as it gets quieter.
queue engine falcon-near F-9ANTobgS0 9 25 4 "volume=pow(10\,0.008*t):eval=frame"
queue engine falcon-far ImoQqNyRL8Y 231 26 4
queue engine falcon-landing LFPdIzdlTps 14.4 8.2 1.5
queue engine starship-near LrHDILdO_p4 2 10.5 2
queue engine starship-mid mPxmLSt5Pp4 114 28 4
queue engine starship-far hIpc_YN7YQM 27 40 4
queue engine starship-landing XGC31lmdS6s 3 18 3
queue engine raptor-vacuum oTQymcS8ApE 28 16 3
queue engine new-glenn-near oWR5tFgJKIQ 304 16 3 "volume=pow(10\,0.012*t):eval=frame"
queue engine new-glenn-far vwP_T8YPTUQ 50 45 4
queue engine be-3-near lympVENm3Sc 4 14 2
# The far one was made with measuring microphones: it goes down to the 14 Hz the solids are loudest at.
queue engine shuttle-near Wg711EB3FgA 20 22 4
queue engine shuttle-far yY__6lpNnFE 27.5 13 2.5 "volume=pow(10\,0.0245*t):eval=frame"
# Without what a dummy head's ears add.
queue engine rs-25-near Uv_CCVvQPO0 228.3 11.7 1.5 "equalizer=f=1900:t=o:w=1:g=-6"
queue loop hull-rumble "$RSE/Engines/Liquid_Heavy-Low.wav" 0 10 1

# The liquid ones have a tone in them that slides down.
for i in 1 2 3; do

    queue shot engine-start-$i "$RSE/Engines/SRB_Burst_Heavy-$i.wav" 0 2 1.6
    queue shot cluster-start-$i "$RSE/Engines/SRB_Burst_Heavy-$i.wav" 0 3 1.8 "asetrate=48000*0.75,aresample=48000"

done

queue shot engine-stop "$BDB/kero_flameout_hard.ogg" 0 4 1.5
queue shot hydrolox-stop-1 "$BDB/hydro_flameout_hard.ogg" 0 4 1.5
queue shot hydrolox-stop-2 "$BDB/hydro_flameout_hard_2.ogg" 0 4 1.5

queue loop air-light "$RSE/Atmosphere/Wind-Light.wav" 0 10 1
queue loop air-heavy "$RSE/Atmosphere/Wind-Heavy.wav" 0 10 1
queue loop plasma "$RSE/Atmosphere/Wind-Burn.wav" 0 10 1
queue loop rattle-low "$RSE/Physics/Hull_RattleLayer-Low.wav" 0 20 1
queue loop rattle-high "$RSE/Physics/Hull_RattleLayer-Medium.wav" 0 20 1
queue shot boom-1 xJSywgvUh6E 65.05 3.9 1.5
queue shot boom-2 "$RSE/Atmosphere/SonicBoom_Far-1.wav" 0 4 1
queue shot boom-3 "$RSE/Atmosphere/SonicBoom_Far-2.wav" 0 4 1
queue shot boom-shuttle av6Ot6eTWsc 2.9 2.7 1.2

queue loop thruster "$RSE/RCS/RCS_Heavy.wav" 0 8 1 "lowpass=f=2500"
queue shot thruster-puff-1 "$RSE/RCS/RCS_Heavy.wav" 1 0.4 0.36 "lowpass=f=2500"
queue shot thruster-puff-2 "$RSE/RCS/RCS_Heavy.wav" 3 0.5 0.46 "lowpass=f=2500"
queue shot thruster-puff-3 "$RSE/RCS/RCS_Heavy.wav" 5 0.35 0.31 "lowpass=f=2500"
queue loop vent 6jxp9g7pY3M 40.2 14 1.5
queue shot separation-1 "$RSE/Decouplers/Decoupler-1.wav" 0 2 0.5
queue shot separation-2 "$RSE/Decouplers/Decoupler-2.wav" 0 2 0.5
queue shot separation-3 "$RSE/Decouplers/Decoupler-3.wav" 0 2 0.5
queue shot explosion-1 "$KSP/Squad/Sounds/sound_explosion_large.wav" 0 8.6 2
queue shot explosion-2 "$KSP/Squad/Sounds/sound_explosion_debris1.wav" 0 5.2 1.5
queue shot explosion-3 "$KSP/Squad/Sounds/sound_explosion_debris2.wav" 0 5.3 1.5
queue shot explosion-far-1 ms1UN9nWwW0 6.6 15 6
queue shot explosion-far-2 ms1UN9nWwW0 157.2 10.5 4
queue shot explosion-far-3 amFK58SSphY 416 12 5 "lowpass=f=300"
queue shot blast-1 ms1UN9nWwW0 43.3 3 1.5
queue shot blast-2 ms1UN9nWwW0 48.8 3 1.5
queue shot blast-3 ms1UN9nWwW0 60.3 4 2
queue shot blast-4 ms1UN9nWwW0 170.4 4.5 2
queue shot burst-1 "$KSP/Squad/Sounds/fireworks_explosion_2.wav" 0 3 1 "asetrate=48000*0.62,aresample=48000"
queue shot burst-2 "$KSP/Squad/Sounds/fireworks_explosion_3.wav" 0 3 1 "asetrate=48000*0.55,aresample=48000"
queue shot burst-3 "$KSP/Squad/Sounds/fireworks_explosion_4.wav" 0 3 1 "asetrate=48000*0.62,aresample=48000"
queue shot tear-1 "$RSE/Physics/Hull_Scrape-1.wav" 0 2 0.8 "asetrate=48000*0.7,aresample=48000"
queue shot tear-2 "$RSE/Physics/Hull_Scrape-2.wav" 0 2 0.8 "asetrate=48000*0.7,aresample=48000"
queue shot debris-1 "$RSE/Physics/Impacts/Hull_Impact-High-3.wav" 0 2.5 0.8
queue shot debris-2 "$RSE/Physics/Impacts/Ground_Impact-High-3.wav" 0 2 0.6
queue shot debris-3 "$RSE/Physics/Impacts/Hull_Impact-Low-3.wav" 0 2 0.6
queue shot debris-4 "$RSE/Physics/Impacts/Ground_Impact-Low-3.wav" 0 2 0.6
# Without the hiss of the jet that feeds it.
queue loop blaze Tkar94QCPNk 2 18 3 "lowpass=f=1600"
queue shot touchdown-1 "$RSE/Physics/Impacts/Ground_Impact-High-1.wav" 0 2 0.5
queue shot touchdown-2 "$RSE/Physics/Impacts/Ground_Impact-High-2.wav" 0 2 0.5
queue shot screech-1 "$RSE/Wheels/Tire_Screech-High.wav" 0 1.6 0.7
queue shot screech-2 "$RSE/Wheels/Tire_Screech-Low.wav" 0 1.6 0.7
queue loop tyres "$RSE/Wheels/Tire_Concrete.wav" 0 8 1
queue shot catch-1 "$RSE/Physics/Impacts/Hull_Impact-High-1.wav" 0 3 0.8
queue shot catch-2 "$RSE/Physics/Impacts/Hull_Impact-High-2.wav" 0 3 0.8
queue shot latch-1 "$RSE/Physics/Impacts/Hull_Impact-Low-1.wav" 0 2 0.5
queue shot latch-2 "$RSE/Physics/Impacts/Hull_Impact-Low-2.wav" 0 2 0.5
queue shot splash xHN3zSp6Ggg 0 3.5 1.2 "asetrate=48000*0.6,aresample=48000"
queue shot parachute aExT1qu5qp8 0 5 1.5
queue loop canopy aExT1qu5qp8 6 12 2

queue loop deluge AySqC2kU0e8 3 14 1.5
queue loop runoff reE62UvBd8I 8 40 3
# Without the whine of the motor.
queue loop crane "$KSP/SquadExpansion/Serenity/Sounds/robo_arm_large_motor_00.wav" 0 5 0.5 "asetrate=48000*0.55,aresample=48000,bandreject=f=456:t=h:w=60,bandreject=f=908:t=h:w=90,lowpass=f=1200"
queue loop servo "$KSP/SquadExpansion/Serenity/Sounds/robo_arm_large_motor_00.wav" 0 2.9 0.4 "bandreject=f=828:t=h:w=120,bandreject=f=1655:t=h:w=200,lowpass=f=600,lowpass=f=600"

queue loop sea uTSbxDrZNJ8 10 40 6
queue loop surf sx5zj6gxm4k 10 55 4
queue loop wind qsNEc3K3TW0 57 20 3
queue loop rain bvp71X1Q5gg 12 40 3
queue loop night E-9klFArOyQ 12 40 3
queue loop day xTPGii-A2VM 60 48 4 "highpass=f=300"
queue shot thunder-1 idaWFYDjBTM 9.5 20 5
queue shot thunder-2 idaWFYDjBTM 35 17 5
queue shot thunder-3 idaWFYDjBTM 80 18 5
queue shot thunder-far-1 yYls4mqmP7Q 14 24 7
queue shot thunder-far-2 yYls4mqmP7Q 141 26 8
queue shot thunder-far-3 yYls4mqmP7Q 262 26 8

queue shot press "$KSP/Squad/Sounds/sound_click_flick.wav" 0 0.12 0.03
queue shot confirm "$KSP/Squad/Sounds/sound_click_tock.wav" 0 0.35 0.1
queue shot back "$KSP/Squad/Sounds/sound_click_latch.wav" 0 0.14 0.03
queue shot warning "$KSP/B9_Aerospace/Sounds/AlarmBeep01.ogg" 0 0.75 0.05 "lowpass=f=1800"
wait
running=0

queue song main-menu-01 soundtrack_files/main_menu_01.mp4
queue song mission-01 soundtrack_files/mission_01.mp4
queue song mission-02 soundtrack_files/mission_02.mp4
queue song mission-03 soundtrack_files/mission_03.m4a
queue song coast-01 soundtrack_files/coast_01.m4a
queue song coast-02 soundtrack_files/coast_02.m4a
queue song coast-03 soundtrack_files/coast_03.m4a
queue song entry-01 soundtrack_files/entry_01.m4a
queue song entry-02 soundtrack_files/entry_2.m4a
queue song misc-01 soundtrack_files/misc_01.m4a
queue song misc-02 soundtrack_files/misc_02.m4a
queue song mission-end soundtrack_files/mission_end.m4a
wait

echo "$(ls "$EFFECTS" | wc -l) sounds and $(ls "$MUSIC" | wc -l) pieces of music are in data/audio."
