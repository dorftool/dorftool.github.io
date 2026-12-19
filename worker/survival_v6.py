"""V6 Survival: tile budget policy and optional learned correction. No V5 weights."""
from pathlib import Path
import hashlib
import numpy as np
from dll_simulator import DllRuleBook, DllGame, spawn_count
from train_radius3_fast import INDEX
from train_radius3_v4 import encode, RING, AROUND, OPP, POW
from train_radius3_v41 import Quality, RAW

ROOT = Path(__file__).resolve().parent
TABLE = ROOT/'artifacts/v43_hour_1216/probability.npy'
SCHEMA = 'survival-6.0'
WIDTH = 16


class InferenceRates:
    # Scoring only needs the spawn rate, not a raw game data export.
    rates=(1.,.5,.32852281146872403,.2821023430147797,.2356818745608354,
           .18926140610689107,.14284093765294673,.0964204691990024,.05000000074505806)
    def quest_chance(self,n):
        return self.rates[min(8,max(0,n))]

def environment():
    if hashlib.sha256(TABLE.read_bytes()).hexdigest() != 'b02c8186d71fd43f74f8146be96a3bbb67ab4449525a72ddc0972d4bafe4d45c':
        raise ValueError('Wrong tile distribution')
    return Quality(InferenceRates(), np.load(TABLE,allow_pickle=False))


def fresh(fill, seed):
    g = DllGame(fill.rules,seed)
    g.reset()
    return g
