"""Mel-Band RoFormer(人聲),供離線分離使用。

``mel_band_roformer.py`` 與 ``attend.py`` 來自 ZFTurbo/Music-Source-Separation-Training
(MIT,見 ``LICENSE-ZFTurbo``),只改了兩處:``Attend`` 改成相對匯入,
``librosa.filters.mel`` 換成 ``mel_filters.py``(照 librosa 預設行為的 numpy 實作,
避免引擎拖進 librosa / numba)。權重是 Kimberley Jensen 的 ``MelBandRoformer.ckpt``
(MIT,huggingface.co/KimberleyJSN/melbandroformer),不隨程式散布,執行時才去找。
"""
