"""Local-only diagnostic client for the desktop host's current-user named pipe."""
import argparse,json,time

def send(pid,command='snapshot',**values):
    deadline=time.monotonic()+4
    while True:
        try:pipe=open(r'\\.\pipe\CocoaRabbitHouse-'+str(pid),'r+b',buffering=0);break
        except OSError:
            if time.monotonic()>=deadline:raise
            time.sleep(.02)
    with pipe:
        pipe.write(json.dumps({'Command':command,**values},ensure_ascii=False).encode('utf-8')+b'\n')
        buf=bytearray()
        while not buf.endswith(b'\n'):
            b=pipe.read(1)
            if not b:break
            buf+=b
        return json.loads(buf)
if __name__=='__main__':
    p=argparse.ArgumentParser();p.add_argument('pid',type=int);p.add_argument('command',nargs='?',default='snapshot');a=p.parse_args()
    print(json.dumps(send(a.pid,a.command),ensure_ascii=False,indent=2))
