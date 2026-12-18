import tkinter
w = tkinter.Tk(); w.title("coppe-tk"); w.geometry("600x300+80+60")
t = tkinter.Text(w, font=("Yu Gothic UI", 12)); t.pack(fill="both", expand=True)
w.after(300, lambda: (w.lift(), w.focus_force(), t.focus_set()))
w.mainloop()
